# DeployBox

[![Next.js](https://img.shields.io/badge/Next.js-16-000000)](https://nextjs.org/)
[![tRPC](https://img.shields.io/badge/tRPC-11-2596BE)](https://trpc.io/)
[![.NET Worker](https://img.shields.io/badge/.NET-Worker%20Service-512BD4)](https://dotnet.microsoft.com/)
[![Docker](https://img.shields.io/badge/Docker-Engine%20API-2496ED)](https://docs.docker.com/engine/api/)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

Push to a GitHub repo, get a live URL. DeployBox watches a repo's default branch,
builds a Docker image from its `Dockerfile`, runs the container, and points
`<subdomain>.<domain>` at it via Nginx — with live build/deploy logs streamed to
the browser as it happens.

🔗 **Live:** [deploybox.emreceyhan.xyz](https://deploybox.emreceyhan.xyz)

![DeployBox landing page](docs/screenshots/landing.jpg)

## Architecture

```
                                   ┌─────────────────────────┐
                                   │        GitHub           │
                                   │  (push webhook / OAuth)  │
                                   └────────────┬─────────────┘
                                                │ POST /api/webhooks/github
                                                ▼
┌───────────────────────────────────────────────────────────────────────┐
│                     deploy-box-client (Next.js)                       │
│                                                                       │
│   Browser (React/MUI) ── tRPC ──▶  routers/{projects,deployments}    │
│         ▲                                    │                       │
│         │ GET /api/log/[id]                  │ RPUSH deploy:queue    │
│         │ (SSE, text/event-stream)           ▼                       │
│   ┌─────┴──────┐                     ┌───────────────┐               │
│   │  Log panel │◀── SUBSCRIBE ───────│     Redis      │               │
│   └────────────┘    logs:<id>        │ queue + pubsub │               │
│                                       │ + log buffer   │               │
│                                       └───────┬────────┘               │
└───────────────────────────────────────────────┼─────────────────────┘
                                                 │ BLPOP deploy:queue
                                                 ▼
                              ┌──────────────────────────────────┐
                              │   DeployBox.Orchestrator (.NET)   │
                              │                                    │
                              │  Worker ─▶ DeploymentProcessor     │
                              │    1. GitService      (git clone)  │
                              │    2. DockerBuildService (build)   │
                              │    3. DockerContainerService (run) │
                              │    4. NginxConfigService (routing) │
                              │                                    │
                              │  every step → DeploymentLogService │
                              │  → PUBLISH logs:<id> + buffer list │
                              └──────────────────┬─────────────────┘
                                                 │ docker.sock
                                                 ▼
                                        ┌──────────────────┐
                                        │  Docker Engine    │
                                        │  (build + run     │
                                        │   containers)      │
                                        └──────────────────┘
```

**Request/data flow for a deploy:**

1. A `git push` to the repo's default branch hits `POST /api/webhooks/github`
   (or a user clicks "Deploy" in the dashboard / adds a new project).
2. The Next.js app validates the webhook signature, writes a `deployments` row
   in Postgres, and pushes a JSON job onto the Redis list `deploy:queue`.
3. The .NET Orchestrator's `Worker` (a `BackgroundService`) blocks on that
   queue, pops the job, and runs `DeploymentProcessor`: clone → build image →
   run container → write Nginx vhost config.
4. Every step calls `DeploymentLogService.SendLogAsync`, which both publishes
   to the Redis Pub/Sub channel `logs:<deploymentId>` **and** appends to a
   capped Redis list (`logs:<deploymentId>:buffer`, last 200 lines / 1h TTL)
   so a client that connects late (or reconnects) still sees recent history.
5. The browser opens an `EventSource` to `GET /api/log/[id]`, a Next.js Route
   Handler that replays the buffer and then subscribes live to the Pub/Sub
   channel, streaming each line down as Server-Sent Events.
6. Once the container is running, the Orchestrator also tails
   `docker logs -f` for a bounded window and forwards those lines through the
   same pipeline, so runtime (not just build-time) output shows up live.
7. On success, Nginx is configured to reverse-proxy
   `<subdomain>.<domain>` to the container's published port.

## Technical decisions

**Why Redis Pub/Sub + a capped buffer instead of just streaming live?** A
client that connects after a deploy has already started (or reconnects after
a drop) still needs to see what already happened. Publishing to a channel
alone loses anything sent before you subscribed, so every log line is also
appended to a capped Redis list (`logs:<id>:buffer`) that a new connection
replays before subscribing live — no missed output, no extra database writes.

**Why SSE instead of WebSockets for log streaming?** The flow is strictly
one-directional (server → browser). SSE gets auto-reconnect and works over
plain HTTP/1.1 with no extra client library, which is the right trade-off
for a log tail — there's nothing the browser needs to send back.

**Why a separate .NET Orchestrator instead of running builds in the Next.js
process?** Building and running Docker containers from inside a web request
handler is slow, blocking, and a bad isolation boundary. A dedicated
background worker polling a Redis queue keeps the web app responsive and
lets deploys run independently of HTTP request lifecycles.

## Getting started

> `docker-compose.yml` in the repo root is the **production** file for the VPS (prebuilt images from Docker Hub,
> an external `gateway-network`, the host's Nginx `conf.d` mounted into the orchestrator). For local development
> run only the databases from it and start the app and the orchestrator from source, as described below.

### Prerequisites

- Node.js 20+
- .NET 10 SDK
- Docker running (Postgres and Redis run in containers; the orchestrator also builds/runs images via the Docker Engine API)
- A GitHub OAuth App (for sign-in). Use `http://localhost:3000` as the homepage URL and
  `http://localhost:3000/api/auth/callback/github` as the authorization callback URL. If you want real
  webhooks, use a publicly reachable `NEXTAUTH_URL` instead.

### 1. Create the environment file

Copy `.env.example` to `.env` in the repository root, then copy it again to `client/.env`.
Fill in the placeholders (OAuth client id/secret, random secrets, passwords). Notes:

- Set `POSTGRES_PASSWORD` and `REDIS_PASSWORD` first, `docker compose` refuses to start without them.
- Use the **same value** for `NEXTAUTH_SECRET` and `JWT_SECRET`. Sessions are signed with `NEXTAUTH_SECRET`
  but verified in `client/proxy.ts` with `JWT_SECRET`; different values make sign-in loop back to `/auth`.
- `ENCRYPTION_KEY` must be different from the two above (it protects tokens at rest).

### 2. Start Postgres and Redis

The compose file does not publish database ports. Add a local `docker-compose.override.yml`:

```yaml
services:
  db:
    ports: ["127.0.0.1:5432:5432"]
  redis:
    ports: ["127.0.0.1:6379:6379"]
```

```bash
docker compose up -d db redis
```

### 3. Install dependencies and set up the database

```bash
cd client
npm install
npm run db:push
```

### 4. Run the app and the orchestrator

```bash
# terminal 1 (from client/)
npm run dev

# terminal 2: load the root .env into the shell first, then
cd DeployBox.Orchestrator
dotnet run
```

The orchestrator reads `ConnectionStrings__Redis` (see `.env.example`) and falls back to `localhost:6379`.

Open [http://localhost:3000](http://localhost:3000), sign in with GitHub, and connect a repository, or use
`/playground` (dev-only) to drive the Redis pub/sub + SSE log pipeline without a real repo or GitHub OAuth.
Note: the orchestrator's Nginx step writes to `/etc/nginx/conf.d` and uses `docker.sock`, so a full deploy is
intended for a Linux host (VPS); the local setup above is verified up to sign-in and the projects dashboard.

### Tests

```bash
# From client/. E2E (Playwright) needs Postgres + Redis running (step 2)
cd client
npm test                  # unit tests (Vitest)
npm run test:e2e          # headless
npm run test:e2e:ui       # interactive UI mode
```

The E2E main-flow tests drive the `/playground` page rather than the real
GitHub OAuth flow, since there's no credentials-based login to automate — a
minted NextAuth session cookie (see `e2e/fixtures/auth.ts`) is used to reach
protected tRPC procedures instead.

## Tech stack

| Layer | Technology | Why |
|---|---|---|
| Frontend | Next.js 16 (App Router, Turbopack), React 19 | Server components + one deploy target for UI and API routes |
| UI | MUI (Material UI), Emotion | Fast to build a consistent dashboard with |
| API | tRPC v11 | End-to-end typed client↔server calls without a separate REST/OpenAPI layer |
| Auth | NextAuth v4 (GitHub OAuth, JWT sessions) | Repo access + identity from the same GitHub login |
| Database | PostgreSQL + Drizzle ORM | Typed schema/migrations, lightweight compared to a full ORM like Prisma |
| Queue / Pub-Sub | Redis (`ioredis` client-side, `StackExchange.Redis` on the worker) | One store for the deploy job queue, log fan-out, and the reconnect log buffer |
| Log streaming | Server-Sent Events (`EventSource` + Route Handler streaming a Redis subscription) | Simpler and more proxy-friendly than WebSockets for one-way log tailing |
| Worker/orchestrator | .NET 10 Worker Service | Long-running background service well suited to sequential build/deploy pipelines |
| Container builds | `Docker.DotNet` against the Docker Engine API | Builds images and runs containers without shelling out to the `docker` CLI |
| Git operations | LibGit2Sharp | In-process clone without depending on a system `git` binary |
| Reverse proxy | Nginx (vhost config generated per subdomain) | Battle-tested static + reverse-proxy routing for `<subdomain>.<domain>` |
| E2E testing | Playwright | Drives the real browser against the real Redis/Postgres-backed app |

## Known limitations / notes

- The repository root `docker-compose.yml` targets the production VPS; local development uses the steps above.
- A full deploy (Nginx vhost + Docker socket) is only exercised on Linux.
