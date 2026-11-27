# Docker walkthrough — Consensus Lab

From the repository root, with Docker running:

```sh
docker compose config --quiet
docker compose up -d --build --wait
docker compose ps
```

The expected services are `consensus-postgres`, `consensus-api` and `consensus-web`, all healthy.
Web/API readiness checks verify database connectivity and applied migrations.

| Service | Local address | Purpose |
|---|---|---|
| Web | http://localhost:8080/learn/study | Study guide, live simulation, labs and theatre |
| API | http://localhost:5101/swagger | Database-backed reads and exports |
| Postgres | localhost:5433 | Persistent application data |
| pgAdmin, optional | http://localhost:5050 | Database inspection with `--profile debug` |

The local seeded demo account is `admin@consensus-lab.dev` / `LocalTeaching2026!`.
Compose publishes on loopback for the local classroom workflow. Inside the Compose network,
Web uses `api:8080` and both hosts use `postgres:5432`.

## Rebuild and inspect

```sh
docker compose up -d --build --wait
docker compose logs --tail 100 web api
curl --fail http://localhost:8080/health
curl --fail http://localhost:5101/health
```

To stop the walkthrough while preserving its database, use `docker compose stop`.
To resume the built images, use `docker compose up -d --wait`.
The `postgres-data` named volume retains accounts and stored runs. Do not delete it as a
routine restart step.

## Common blockers

| Symptom | Action |
|---|---|
| Docker daemon unavailable | Start Docker Desktop and rerun the launch command. |
| Port 8080 or 5101 already in use | Identify the process with `lsof -nP -iTCP:8080 -iTCP:5101 -sTCP:LISTEN`. Stop an obsolete local simulator host before Compose takes that port. |
| Web/API unhealthy | Read `docker compose logs --tail 100 web api postgres`; migrations/database must succeed. |
| UI still looks old | Confirm the Compose web is healthy, then reload the browser after rebuilding. |
| Live controls require login | Sign in to the local Web app; the read API does not own simulations. |
| A page reports a circuit error | Preserve its logs and reproduce the exact interaction. An HTTP 200 on the home page does not establish that interaction passed. |

## Validate the implementation

```sh
dotnet test BlockchainConsensusSimulator.sln -c Release
npm ci --prefix tools/theatre-qa
npm --prefix tools/theatre-qa run academy
```

QA uses installed Chrome and creates local demonstration runs. Logs and screenshots are under
`tools/theatre-qa/out/`. See the Semester IV verification and the instructor guide for the walkthrough.

The Docker images use multi-stage .NET builds. PostgreSQL's health check gates API startup;
API readiness gates Web startup. These local defaults are a teaching setup, not a deployment
configuration for an Internet-facing service.

## Development demo on Bharat Medha

The reviewer URL is <https://consensus.bharatmedha.com>. It serves the same development Web container and PostgreSQL volume as <http://localhost:8080>. The tunnel reaches only the password-protected Web gateway. The API and database keep their loopback host bindings.

On the configured Mac, run from the repository root:

```sh
export TUNNEL_UID="$(id -u)"
docker compose -f docker-compose.yml -f docker-compose.tunnel.yml up -d --build --wait
docker compose -f docker-compose.yml -f docker-compose.tunnel.yml ps
```

Use the browser prompt credentials from the private local file `~/.config/consensus-simulator/reviewer-access.txt`. The application's own role-based login follows for restricted pages. Give the gateway password only to trusted reviewers who may see the development data. The data and controls are shared with the local instance.

The gateway uses `~/.config/consensus-simulator/reviewer.htpasswd`. The connector uses the dedicated tunnel credential in `~/.cloudflared/` identified by the tunnel configuration. Preserve these files privately when moving the deployment. Cloudflare DNS in the **bharatmedha.com** zone contains a proxied CNAME named `consensus` targeting the tunnel UUID at `cfargotunnel.com`. The local cloudflared management certificate defaults to another zone. Manage this hostname in the Bharat Medha zone.

To take only remote access offline while leaving the development application running:

```sh
TUNNEL_UID="$(id -u)" docker compose -f docker-compose.yml -f docker-compose.tunnel.yml stop tunnel review-gateway
```

The public demo requires this Mac to be awake with Docker Desktop running.
