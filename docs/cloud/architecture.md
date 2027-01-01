# Cloud architecture

## Diagram

```mermaid
flowchart TB
    U[Baker's browser]
    GH[GitHub Actions<br/>build · test · scan · deploy]
    REG[(GitHub Container Registry<br/>5 images)]
    DNS[DuckDNS<br/>1loaf.duckdns.org]
    LE[Let's Encrypt]
    CL[Claude API]

    subgraph AWS["AWS · region us-east-1"]
        subgraph SG["Security group launch-wizard-1 · inbound 22, 80, 443"]
            subgraph EC2["EC2 t2.small · Ubuntu 24.04 · 30 GB EBS · IAM role"]
                CADDY[Caddy<br/>:80 :443, TLS]
                subgraph NET["Docker network backend (not published)"]
                    WEB[web client]
                    CORE[Core API]
                    AST[AI Assistant]
                    NTF[Notification]
                    DB[(PostgreSQL 16)]
                    MQ[(RabbitMQ)]
                    RD[(Redis)]
                    MON[Prometheus · Grafana<br/>Loki · Alertmanager]
                    BK[daily backup]
                end
            end
        end
        S3[(Amazon S3<br/>private bucket · photos)]
    end

    U -->|HTTPS 443| CADDY
    DNS -.->|A record| CADDY
    LE -.->|certificate, HTTP-01 on 80| CADDY
    CADDY --> WEB
    CADDY -->|/core| CORE
    CADDY -->|/assistant| AST
    CADDY -->|/notify| NTF
    CORE --> DB
    CORE --> RD
    CORE -->|events| MQ
    MQ --> NTF
    AST --> CORE
    AST -->|HTTPS| CL
    CORE -->|"photos · IAM role, no key"| S3
    BK --> DB
    GH -->|push images| REG
    GH -->|SSH 22: compose pull, migrate, up| EC2
    REG -->|pull| EC2
```

## Resources

Everything the project has deployed.

| # | Resource | Identifier | Configuration | Purpose |
|---|---|---|---|---|
| 1 | EC2 instance | `i-0d481ad0b4a361b1a` | `t2.small` (1 vCPU, 2 GB), Ubuntu 24.04 LTS, `us-east-1d` | runs the whole stack with Docker Compose |
| 2 | EBS volume | root volume of the instance | 30 GB general purpose SSD | system, images, database, logs, backups |
| 3 | Public IPv4 address | `54.147.208.238` | attached to the instance | the address the domain points to |
| 4 | Security group | `launch-wizard-1` | inbound TCP 22, 80, 443; all outbound | the firewall of the instance |
| 5 | Key pair | `Bread` | RSA, private key kept by the owner | administrator SSH access |
| 6 | S3 bucket | `oneloaf-photos-prod` | private, public access blocked, `us-east-1`, prefix `photos/` | photo files (managed service) |
| 7 | IAM role and instance profile | `oneloaf-ec2` | one inline policy: get, put and delete objects of the bucket | lets the instance use the bucket without a stored key |

Outside AWS, free of charge: the domain name at DuckDNS, the certificates of Let's Encrypt, the repository, Actions and
the container registry at GitHub.

## Managed service: Amazon S3

Photos of ingredients, recipes and bakes and the media of recipe stages (photos and videos) are files; everything else is
rows in PostgreSQL. The files are kept in S3
rather than on the disk of the server:

- they survive the server: the instance can be replaced or resized without copying files;
- S3 stores them redundantly, so they need no backup job of their own;
- the disk of a small instance does not fill with images.

How it works:

1. The Core API depends on a small port, [`IPhotoStorage`](../../src/Services/CoreApi/OneLoaf.CoreApi.Application/History/IPhotoStorage.cs)
   (save, open, temporary link, delete). Two implementations exist: [`S3PhotoStorage`](../../src/Services/CoreApi/OneLoaf.CoreApi.Infrastructure/Persistence/S3PhotoStorage.cs)
   and `LocalPhotoStorage` (a Docker volume, used in development). `Storage__Provider` chooses one.
2. An upload is checked by the API (a photo: JPEG, PNG or WebP by content, at most 5 MB; a video of a stage: MP4 or WebM,
   at most 50 MB) and written as
   `photos/<owner>/<kind>/<id>-<random>.<ext>`; the database keeps the key.
3. The bucket is private. A photo is always read through the API, which first checks that the reader may see it: the
   owner for ingredients, recipes and bakes, anyone for a recipe published to the library. A video of a stage is the
   exception, because a `<video>` element cannot send the bearer token: after the same check the API returns a
   pre-signed S3 link that is valid for 30 minutes, and the browser plays the file from it.
4. The service has no AWS key. The SDK takes temporary credentials from the IAM role of the instance, which allows
   exactly three actions on exactly this bucket.

## Network

| Port | Open to | Listener | Purpose |
|---|---|---|---|
| 22/tcp | anywhere | OpenSSH | administration and deployment (GitHub-hosted runners have no fixed address); key only, password login is off |
| 80/tcp | anywhere | Caddy | redirect to HTTPS and the Let's Encrypt HTTP-01 challenge |
| 443/tcp | anywhere | Caddy | the application |
| everything else | nobody | — | not in the security group |

- The security group is the only firewall; the host firewall (`ufw`) is off.
- Only Caddy publishes ports. PostgreSQL (5432), RabbitMQ (5672, 15672), Redis (6379), the three services (8080),
  Prometheus (9090), Grafana (3000), Loki (3100) and Alertmanager (9093) listen only inside the Docker network
  `backend`, so they are unreachable from outside even if the security group were opened.
- Caddy terminates TLS with a certificate it obtains and renews itself, adds HSTS and other security headers, and
  routes by path: `/core`, `/assistant`, `/notify` to the services, `/grafana` to Grafana behind basic authentication,
  everything else to the web client. `/metrics` of any service answers `404` from outside.
- Outbound traffic is unrestricted: image pulls from `ghcr.io`, the Claude API, S3, Let's Encrypt, Web Push services.
- The instance metadata service requires session tokens (IMDSv2) with a hop limit of 2, so that the Core API container
  can obtain the credentials of the role.

## Secrets

No secret is in the repository or in an image.

| Secret | Kept in | Reaches the service as |
|---|---|---|
| database, RabbitMQ and Redis passwords, JWT signing key, Claude API key, VAPID keys, SMTP credentials, Grafana password and its hash, optional Telegram credentials | GitHub Environment `production`, secret `PRODUCTION_ENV` | the deploy job writes it to `/opt/oneloaf/.env` (mode 600, owner `ubuntu`); Docker Compose passes each value to the environment of the container that needs it |
| SSH key of the deployment and the host key of the server | GitHub Environment secrets `DEPLOY_SSH_KEY`, `DEPLOY_KNOWN_HOSTS` | used by the deploy job only |
| access to the S3 bucket | nowhere: IAM role `oneloaf-ec2` | temporary credentials from the instance metadata service, rotated by AWS |
| token for the container registry | the `GITHUB_TOKEN` of the workflow run | used for one `docker login` during a deployment, then logged out |

Non-secret settings of the deployment (`DEPLOY_HOST`, `DEPLOY_USER`, `DEPLOY_PATH`, `DOMAIN`) are variables of the same
environment. `.env` is in `.gitignore`; [`.env.example`](../../.env.example) lists every name with a comment and no
value; the workflow `security` scans every push for secrets (gitleaks).

## Deployment pipeline

```mermaid
flowchart LR
    P[push to master] --> W[service workflow<br/>build · tests · coverage gate]
    W --> I[image to ghcr.io]
    I --> D[deploy workflow]
    D --> S1[copy compose files]
    S1 --> S2[write .env from the secret]
    S2 --> S3[pull · run migrations · up -d]
    S3 --> S4[smoke test: / and three /health/ready]
```

A service is deployed only after its own workflow has passed; only containers whose image changed are recreated; the
migrator applies pending database migrations before the services start. Runs are listed under *Actions → deploy*.

## Monitoring and backups

| What | How |
|---|---|
| metrics | Prometheus scrapes the three services, PostgreSQL, RabbitMQ and the host every 15 s |
| dashboards | Grafana at `/grafana` (basic authentication): requests, errors, latency, queue depth, reminders, assistant tokens and cost |
| logs | structured JSON from every service in Loki, searchable by correlation id |
| alerts | Alertmanager: service down, high error rate, high latency, failed reminders, dead letters, assistant cost, database down, disk space |
| health | `/health/ready` of every service; checked by Docker and by the smoke test of each deployment |
| database backup | a container writes a compressed dump every night to `/opt/oneloaf/backups` and removes those older than 14 days; `deploy/backup/restore-test.sh` restores a dump into a scratch database to prove it is usable |

## Cost

Approximate monthly cost at on-demand prices in `us-east-1`:

| Resource | Per month |
|---|---|
| EC2 `t2.small`, running all month | about 17 USD |
| EBS, 30 GB | about 2.50 USD |
| public IPv4 address | about 3.60 USD |
| S3, a few megabytes of photos and their requests | under 0.01 USD |
| data transfer out, first 100 GB | 0 |
| **Total** | **about 23 USD** |

The Claude API is billed separately by Anthropic and capped by the service at 4.50 USD a month.
