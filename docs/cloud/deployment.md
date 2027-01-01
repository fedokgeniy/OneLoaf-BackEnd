# Deployment

Every step from an empty AWS account to the running application. Commands are for the AWS CLI v2 and for a shell on
the server; each AWS step can also be done in the console, where the section names are given.

Values used below; replace them with your own.

| Name | Value in this deployment |
|---|---|
| region | `us-east-1` |
| instance | `t2.small`, Ubuntu Server 24.04 LTS, 30 GB disk |
| key pair | `Bread` |
| security group | `launch-wizard-1` |
| bucket | `oneloaf-photos-prod` |
| IAM role | `oneloaf-ec2` |
| domain | `1loaf.duckdns.org` |
| directory on the server | `/opt/oneloaf` |

## 1. Network: security group

```bash
aws ec2 create-security-group --group-name launch-wizard-1 --description "OneLoaf web server"
for port in 22 80 443; do
  aws ec2 authorize-security-group-ingress --group-name launch-wizard-1 --protocol tcp --port $port --cidr 0.0.0.0/0
done
```

Console: *EC2 → Security Groups → Create*. Three inbound rules and nothing else: SSH 22, HTTP 80, HTTPS 443. SSH stays
open to any address because deployments come from GitHub-hosted runners, which have no fixed address; the server
accepts keys only.

## 2. Storage: S3 bucket

```bash
aws s3api create-bucket --bucket oneloaf-photos-prod --region us-east-1
aws s3api put-public-access-block --bucket oneloaf-photos-prod \
  --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
```

Console: *S3 → Create bucket*, keep *Block all public access* on. Bucket names are unique across AWS: choose another
name if this one is taken, and use it in the next steps.

## 3. Access without keys: IAM role

The instance gets a role that may read, write and delete objects of this bucket and nothing else.

```bash
aws iam create-role --role-name oneloaf-ec2 --assume-role-policy-document '{
  "Version": "2012-10-17",
  "Statement": [{ "Effect": "Allow", "Principal": { "Service": "ec2.amazonaws.com" }, "Action": "sts:AssumeRole" }]
}'
aws iam put-role-policy --role-name oneloaf-ec2 --policy-name oneloaf-photos --policy-document '{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
    "Resource": "arn:aws:s3:::oneloaf-photos-prod/*"
  }]
}'
aws iam create-instance-profile --instance-profile-name oneloaf-ec2
aws iam add-role-to-instance-profile --instance-profile-name oneloaf-ec2 --role-name oneloaf-ec2
```

Console: *IAM → Roles → Create role → AWS service → EC2*, then add the inline policy above.

## 4. Server: EC2 instance

```bash
aws ec2 create-key-pair --key-name Bread --query KeyMaterial --output text > Bread.pem && chmod 400 Bread.pem
aws ec2 run-instances --image-id <Ubuntu 24.04 LTS AMI of the region> --instance-type t2.small --key-name Bread \
  --security-groups launch-wizard-1 --iam-instance-profile Name=oneloaf-ec2 \
  --block-device-mappings 'DeviceName=/dev/sda1,Ebs={VolumeSize=30,VolumeType=gp3}' \
  --metadata-options 'HttpTokens=required,HttpPutResponseHopLimit=2'
```

Console: *EC2 → Launch instance*; under *Advanced details* choose the IAM instance profile, set *Metadata version* to
*V2 only* and *Metadata response hop limit* to 2. The hop limit matters: the Core API runs in a container, one network
hop further from the metadata service than the host, and with the default of 1 it cannot obtain the credentials of the
role.

For an instance that already runs:

```bash
aws ec2 associate-iam-instance-profile --instance-id <id> --iam-instance-profile Name=oneloaf-ec2
aws ec2 modify-instance-metadata-options --instance-id <id> --http-tokens required --http-put-response-hop-limit 2
```

## 5. Domain

Point a domain at the public address of the instance. This deployment uses a free DuckDNS name: sign in at
<https://www.duckdns.org>, create the subdomain and enter the address. Caddy needs the name to resolve before it can
obtain a certificate.

The public address of an instance changes when the instance is stopped and started. Either keep it running, or
allocate an Elastic IP (*EC2 → Elastic IPs → Allocate → Associate*) and release it when the project ends.

## 6. Prepare the server

```bash
ssh -i Bread.pem ubuntu@<address>

sudo apt-get update && sudo apt-get install -y docker.io docker-compose-v2
sudo usermod -aG docker ubuntu                      # log out and in again
sudo mkdir -p /opt/oneloaf && sudo chown ubuntu:ubuntu /opt/oneloaf

# 2 GB of memory is tight for 15 containers: a swap file keeps the stack stable
sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile && sudo mkswap /swapfile && sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
```

Nothing else is installed on the host: .NET, PostgreSQL, RabbitMQ and the rest run in containers.

## 7. Configuration and secrets

All settings are one file, the server's `.env`. Create it from [`.env.example`](../../.env.example), which explains
every name:

| Group | Names | How to obtain |
|---|---|---|
| database | `POSTGRES_PASSWORD`, `ONELOAF_ADMIN_PASSWORD`, `ONELOAF_APP_PASSWORD`, `ONELOAF_READER_PASSWORD` | `openssl rand -hex 24` each |
| message broker and cache | `RABBITMQ_DEFAULT_USER`, `RABBITMQ_DEFAULT_PASS`, `REDIS_PASSWORD` | generated |
| tokens | `Jwt__SigningKeyPem`, `Jwt__PublicKeyPem`, `Jwt__Issuer`, `Jwt__Audience` | the RSA key pair command is in `.env.example` |
| assistant | `Anthropic__ApiKey`, `Anthropic__Model`, `Assistant__MonthlyBudgetUsd` | key from the Anthropic console |
| reminders | `Notification__VapidPublicKey`, `Notification__VapidPrivateKey`, `Notification__VapidSubject` | VAPID key pair, command in `.env.example` |
| letters | `Smtp__Host`, `Smtp__Port`, `Smtp__User`, `Smtp__Password`, `Smtp__From` | account of an SMTP provider; while `Smtp__Host` is empty no letter is sent, a new account counts as confirmed at once and signs in without a letter, and *Forgot your password* sends nothing |
| photos | `Storage__Provider=s3`, `Storage__S3Bucket=oneloaf-photos-prod`, `Storage__S3Region=us-east-1`, `Storage__S3Prefix=photos` | from step 2; no key, the role of step 3 is used |
| site | `DOMAIN`, `ACME_EMAIL`, `GHCR_OWNER`, `Cors__AllowedOrigins` | the domain of step 5 |
| monitoring | `GRAFANA_ADMIN_PASSWORD`, `GRAFANA_BASIC_AUTH_HASH`, optional `TELEGRAM_BOT_TOKEN` and `TELEGRAM_CHAT_ID` for alerts | `docker run --rm caddy:2-alpine caddy hash-password` for the hash |

The file is never committed. It is stored as a secret of the repository and written to the server by the deployment:

*GitHub → Settings → Environments → New environment* `production`:

| Kind | Name | Value |
|---|---|---|
| variable | `DEPLOY_HOST` | the domain |
| variable | `DEPLOY_USER` | `ubuntu` |
| variable | `DEPLOY_PATH` | `/opt/oneloaf` |
| variable | `DOMAIN` | the domain |
| secret | `PRODUCTION_ENV` | the whole content of the `.env` file |
| secret | `DEPLOY_SSH_KEY` | a private key whose public half is in `~/.ssh/authorized_keys` of `ubuntu` |
| secret | `DEPLOY_KNOWN_HOSTS` | output of `ssh-keyscan <domain>` |

```bash
gh secret set PRODUCTION_ENV --env production < production.env
```

To change a setting later, change the secret and run the deployment again: the file on the server is rewritten by
every deployment.

## 8. Deploy

*GitHub → Actions → deploy → Run workflow*, or push to `master`: after the workflow of a service has passed its tests
and published its image, `deploy` runs by itself. It

1. copies `deploy/` (Compose file, Caddy, Prometheus, Grafana, Loki configuration) to the server,
2. writes `.env` from the secret with mode 600,
3. pulls the images from the GitHub Container Registry,
4. runs the migrator, which creates or updates the database,
5. starts the stack with `docker compose up -d`,
6. requests `/` and the three `/health/ready` addresses until they answer.

The first start takes a few minutes: Caddy obtains the certificate and PostgreSQL initializes.

## 9. Verify

```bash
curl -s -o /dev/null -w '%{http_code}\n' https://1loaf.duckdns.org/                       # 200
for s in core assistant notify; do
  curl -s -o /dev/null -w "$s %{http_code}\n" https://1loaf.duckdns.org/$s/health/ready    # 200 each
done

ssh -i Bread.pem ubuntu@1loaf.duckdns.org 'docker ps --format "{{.Names}}\t{{.Status}}"'   # 15 containers, services healthy
```

The managed storage: register in the application, add a photo to an ingredient, then list the bucket with the
credentials of the account owner (the role of the instance may read, write and delete objects but not list them), or
open *S3 → oneloaf-photos-prod → photos/* in the console:

```bash
aws s3 ls s3://oneloaf-photos-prod/photos/ --recursive       # the uploaded file is listed
```

Removing the photo in the application removes the object. On the server, the Core API shows which storage it uses and
that it reaches the role:

```bash
docker exec oneloaf-core-api-1 printenv Storage__Provider                                   # s3
docker run --rm --network oneloaf_backend amazon/aws-cli sts get-caller-identity --query Arn # …assumed-role/oneloaf-ec2/…
```

## Moving existing photos to S3

When the stack ran with `Storage__Provider=local` before, copy the files once. Object keys equal the file paths, so
the database needs no change.

```bash
docker run --rm --network host -v oneloaf_photos:/photos:ro amazon/aws-cli --region us-east-1 \
  s3 cp /photos s3://oneloaf-photos-prod/photos/ --recursive
```

The command runs on the server and uses the role of the instance. It is `cp` and not `sync` because the role may not
list the bucket, which `sync` needs. Then set the four `Storage__` values of step 7 in the secret and deploy.

## Remove everything

After the review, so that nothing keeps costing money:

```bash
# 1. the instance; its root volume and public address go with it
aws ec2 terminate-instances --instance-ids <id>
aws ec2 wait instance-terminated --instance-ids <id>

# 2. an Elastic IP, if one was allocated (an unattached one is billed)
aws ec2 release-address --allocation-id <eipalloc-id>

# 3. the bucket with its objects
aws s3 rb s3://oneloaf-photos-prod --force

# 4. the role and its profile
aws iam remove-role-from-instance-profile --instance-profile-name oneloaf-ec2 --role-name oneloaf-ec2
aws iam delete-instance-profile --instance-profile-name oneloaf-ec2
aws iam delete-role-policy --role-name oneloaf-ec2 --policy-name oneloaf-photos
aws iam delete-role --role-name oneloaf-ec2

# 5. the security group and the key pair (free, removed for tidiness)
aws ec2 delete-security-group --group-name launch-wizard-1
aws ec2 delete-key-pair --key-name Bread
```

Check afterwards that these show nothing of the project: *EC2 → Instances*, *Volumes*, *Snapshots*, *Elastic IPs*;
*S3*; *IAM → Roles*; and *Billing → Bills* a day later. Outside AWS, delete the DuckDNS subdomain and revoke the Claude
API key.
