# OneLoaf in the cloud

OneLoaf runs on Amazon Web Services: one virtual machine with the whole stack in containers, an S3 bucket for the
photos, and a pipeline in GitHub Actions that builds, tests and deploys every change of `master`.

- Application: <https://1loaf.duckdns.org> (public IPv4 `54.147.208.238`)
- Repository: <https://github.com/fedokgeniy/OneLoaf-BackEnd> (public, full commit history)

## Documents

| Document | Contents |
|---|---|
| [Architecture](architecture.md) | diagram, every deployed resource, network and open ports, where the secrets are, monitoring and backups, monthly cost |
| [Deployment](deployment.md) | every step from an empty AWS account to the running application, how updates are deployed, how to verify, how to remove everything |

## Criteria: where it is implemented and how to check

| Stated in the criterion | Where it is implemented | How to check |
|---|---|---|
| Public address of the application in the cloud | <https://1loaf.duckdns.org>, EC2 instance in `us-east-1` | open it; `curl -I https://1loaf.duckdns.org/core/health/ready` returns `200` |
| Repository with a visible commit history | <https://github.com/fedokgeniy/OneLoaf-BackEnd> | *Commits* and *Pull requests* tabs; deployments in *Actions → deploy* |
| No keys, passwords or tokens in the repository | `.env` is ignored by Git, [`.env.example`](../../.env.example) holds names only; every push is scanned | job *Secret scan (gitleaks)* of [`security.yml`](../../.github/workflows/security.yml) |
| Step-by-step deployment and configuration | [deployment.md](deployment.md) | follow it on a new instance; the stack is [`deploy/docker-compose.prod.yml`](../../deploy/docker-compose.prod.yml) |
| Cloud architecture and the list of deployed resources | [architecture.md](architecture.md) § Diagram, § Resources | compare with the EC2, S3 and IAM consoles |
| At least one managed cloud service | Amazon S3 holds the photos of ingredients, recipes and bakes: [architecture.md](architecture.md) § Managed service; code in [`S3PhotoStorage.cs`](../../src/Services/CoreApi/OneLoaf.CoreApi.Infrastructure/Persistence/S3PhotoStorage.cs) | add a photo to an ingredient in the application, then see the object in the S3 console under `oneloaf-photos-prod/photos/`; on the server `docker exec oneloaf-core-api-1 printenv Storage__Provider` prints `s3` |
| Secrets in a secret store or in the environment of the service, not in code | GitHub Environment secrets → `.env` on the server (mode 600) → container environment; S3 access through the IAM role of the instance, without any key: [architecture.md](architecture.md) § Secrets | *Settings → Environments → production* shows the secret names; on the server `stat -c %a /opt/oneloaf/.env` prints `600` |
| Network: firewall or security group rules, open ports | security group with 22, 80 and 443 inbound; everything else stays inside the Docker network: [architecture.md](architecture.md) § Network | `nmap -Pn -p 22,80,443,5432,5672,6379,3000,9090 54.147.208.238`: only the first three are open |
| No paid resources left after the review | [deployment.md](deployment.md) § Remove everything | the five steps there; afterwards the EC2, EBS, S3 and IAM consoles show nothing of the project |

## What runs where

| Where | What |
|---|---|
| EC2 instance | Caddy (HTTPS), web client, Core API, AI Assistant, Notification, PostgreSQL 16, RabbitMQ, Redis, Prometheus, Grafana, Loki, Alertmanager, exporters, daily backup: 15 containers |
| Amazon S3 | photo files |
| GitHub Actions | build, tests, security scans, image publishing, deployment |
| GitHub Container Registry | the five images of the application |
| Outside AWS | Claude API (the assistant), Let's Encrypt (certificates), DuckDNS (the domain name) |
