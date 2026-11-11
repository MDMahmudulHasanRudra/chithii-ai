# Rudra AI

Self-hosted AI platform: **ASP.NET Core + llama.cpp (C++) + Next.js + PostgreSQL**.
No Python anywhere in the runtime path.

Everything runs locally or on a VPS through Docker Compose. Models stay on disk as GGUF files
and never enter an image.

## Quick start

```powershell
# 1. Secrets (already created on this machine; copy from .env.example on a fresh clone)
Copy-Item .env.example .env      # then edit POSTGRES_PASSWORD

# 2. Build and start everything
docker compose up -d --build

# 3. Open the console
#    http://localhost:3000
```

Sign in with **admin / admin** (seeded on first start; change it before exposing the app).

On first boot the API applies the EF Core migration, creates the admin user, scans
`./models` for `*.gguf` files, registers them, and auto-loads the smallest enabled model.

## Services

| Service   | Image / build            | Port                | Notes                                  |
| --------- | ------------------------ | ------------------- | -------------------------------------- |
| `frontend`| Next.js 16 standalone    | `3000` (public)     | Proxies `/api/*` and `/v1/*` to backend |
| `backend` | .NET 10 + llama-server   | `127.0.0.1:5080`    | Owns the DB, auth, model lifecycle      |
| `postgres`| PostgreSQL 17            | internal 5432       | Volume `rudraai_postgres-data`          |
| llama.cpp | child process of backend | `127.0.0.1:8081`    | Started/stopped by the Model Manager    |

The inference engine runs **inside the backend container** as a child process. That is what
makes load / unload / switch atomic: the API kills the old process and spawns a new one with
the new model. The binary path is configurable (`Inference__ServerBinary`) if you later want
to move inference into a separate container or point at a GPU host.

Nothing except the frontend port is published. `llama.cpp` is never reachable from outside.

## Features

- **Dashboard** — inference state, model, token totals, host memory, recent requests (polled).
- **Chat** — streaming answers, per-session history, reasoning channel, knowledge toggle.
- **Models** — GGUF registry, rescan, upload/import, load/unload/switch, live server log tail.
- **Knowledge** — text/markdown documents, chunked and injected as context (keyword retrieval).
- **API keys** — create (shown once), revoke, optional per-minute rate limit.
- **Usage** — per-request tokens, duration, status; clear log.
- **Settings** — context size, GPU layers, threads, temperature, max tokens, system prompt, thinking mode.
- **OpenAI compatibility** — `GET /v1/models`, `POST /v1/chat/completions` (streaming and non-streaming).
- **Auth** — cookie session for the console, bearer API keys for `/v1`.

## API

Console (cookie auth):

```
POST   /api/auth/login          { "username": "admin", "password": "admin" }
POST   /api/auth/logout
GET    /api/auth/me
GET    /api/dashboard
GET    /api/models              POST /api/models/scan | /api/models/{id}/load | /api/models/unload
GET    /api/models/status       POST /api/models/import        (multipart, field "file")
GET    /api/chat/sessions       POST /api/chat/sessions
GET    /api/chat/sessions/{id}  PATCH, DELETE
GET    /api/chat/search?q=
POST   /api/chat/sessions/{id}/messages    → text/event-stream
GET    /api/apikeys             POST /api/apikeys              DELETE /api/apikeys/{id}
GET    /api/knowledge           POST /api/knowledge/upload | /api/knowledge/text
DELETE /api/knowledge/{id}
GET    /api/settings            PUT /api/settings
GET    /api/usage               DELETE /api/usage
```

Stream events from `/api/chat/sessions/{id}/messages`:

```
data: {"type":"reasoning","text":"..."}
data: {"type":"delta","text":"..."}
data: {"type":"done","payload":{"messageId":"...","promptTokens":37,"completionTokens":8,"durationMs":612}}
```

OpenAI-compatible (bearer API key, or an admin cookie):

```powershell
$key = "rudra_..."   # create in API Keys
Invoke-RestMethod http://localhost:5080/v1/chat/completions -Method Post `
  -ContentType "application/json" -Headers @{ Authorization = "Bearer $key" } `
  -Body '{"model":"qwen3-0.6b-q4_k_m","messages":[{"role":"user","content":"Hello"}]}'
```

Only the subset we implement is supported (no tools, no vision, no logprobs).

## Layout

```
RudraAI/
├── src/RudraAI.Api/        ASP.NET Core API (Controllers, Data, Entities, Services, Auth)
│   └── Migrations/         EF Core migrations
├── src/web/                Next.js console (app router, src/app/(app)/…)
├── models/qwen3/           GGUF weights — git-ignored, mounted at /models
├── scripts/start-model.ps1 Standalone llama-server for Windows dev
├── docker-compose.yml
└── .env                    secrets (git-ignored) · .env.example
```

## Local development (no Docker for the app)

```powershell
docker compose up -d postgres      # uncomment the 5432 port mapping first
cd src/RudraAI.Api
dotnet run                         # http://localhost:5080, reads ../.env
```

```powershell
cd src/web
npm run dev                        # http://localhost:3000, proxies to :5080
```

## Configuration

| Key | Default | Meaning |
| --- | --- | --- |
| `Inference__ServerBinary` | `llama-server` | Path/name of the llama.cpp server binary |
| `Inference__ModelsDirectory` | `/models` | Folder scanned for `*.gguf` |
| `Inference__Port` | `8081` | Loopback port used by llama-server |
| `Inference__StartupTimeoutSeconds` | `180` | How long to wait for the model to load |
| `Inference__AutoLoad` | `true` | Load the last-used model on startup |
| `ConnectionStrings__Default` | — | Npgsql connection string |

Runtime settings (context size, GPU layers, threads, temperature, max tokens, thinking,
system prompt) are stored in `SystemSettings` and editable from the UI. Context size and
GPU layers only take effect on the next model load.

## Known limitations

- **Knowledge retrieval is keyword based**, not vector search — no embedding model is
  installed. Swapping in an embeddings endpoint is the next step for real RAG.
- **One model resident at a time.** Switching unloads the previous model first, which is
  deliberate for a single-GPU/16 GB host.
- Token counts for streamed answers come from llama.cpp's `usage` chunk; when absent they
  are estimated as `characters / 4`.
- HTTP only. Put a TLS-terminating reverse proxy in front, then set
  `CookieSecurePolicy.Always` for the auth cookie.
- Default credentials are `admin` / `admin` until changed — do not expose the console
  publicly with them.
