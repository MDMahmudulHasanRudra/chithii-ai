# Rudra AI

Self-hosted AI platform: **ASP.NET Core + llama.cpp (C++) + Next.js + PostgreSQL**.
No Python anywhere in the runtime path.

Everything runs locally or on a VPS through Docker Compose. Models stay on disk as GGUF files
and never enter an image.

## Quick start

```powershell
# 1. Settings: copy the example, then set POSTGRES_PASSWORD in .env
Copy-Item .env.example .env

# 2. Build and start everything
docker compose up -d --build

# 3. Open the console, then add a model on the Models page (see "Choosing a model")
#    http://localhost:3000
```

Sign in with **admin / admin**, or with `Admin__InitialPassword` if you set it in `.env` before the
first start. Change the password before anybody else can reach the app; a new one needs at least 8 characters.

On first boot the API applies the EF Core migrations, creates the admin user, scans
`./models` for `*.gguf` files, registers them, and loads the smallest enabled model. Later starts
load the model that was used last.

## Choosing a model

The defaults are tuned for a small model and for English first. Any chat model in GGUF format works;
these sizes are for the Q4_K_M files.

| Model | File size | Good for |
| --- | --- | --- |
| [Qwen3-0.6B](https://huggingface.co/unsloth/Qwen3-0.6B-GGUF) | 0.4 GB | Fast first setup, short English answers. Facts and other languages are often wrong. |
| [Qwen3-1.7B](https://huggingface.co/ggml-org/Qwen3-1.7B-GGUF) | 1.3 GB | A better everyday model that is still small |
| [Qwen3-4B](https://huggingface.co/Qwen/Qwen3-4B-GGUF) | 2.5 GB | Better answers, slower without a graphics card |
| [Qwen3-8B](https://huggingface.co/Qwen/Qwen3-8B-GGUF) | 5 GB | Workspace / Code runs, longer reasoning |

**Add a model by name.** On the Models page, type its name from [Hugging Face](https://huggingface.co/models?library=gguf),
for example `Qwen/Qwen3.5-4B`, or paste the address of its page. The app shows the versions that exist,
marks the one that suits the memory of the server, downloads it there and starts it. You can close the
page meanwhile. A download that breaks off goes on where it stopped, and every file is checked against
the checksum that Hugging Face publishes. Models that ask for permission on Hugging Face cannot be
downloaded; choose an open upload of the same model.

You can also upload a `.gguf` file there, or copy one into `models/` and press **Rescan**. Models get the
sampling values that their makers recommend where these are known.

**Speed.** Measured with Qwen3-0.6B on a laptop with 4 cores (Intel i5-1145G7):

| Where | Reads the prompt | Writes the answer |
| --- | --- | --- |
| Docker, 4 threads | 80 to 140 tokens/s | about 48 tokens/s |
| Docker, 8 threads | about 140 tokens/s | 1.6 tokens/s |
| Windows without Docker, integrated graphics (Vulkan) | about 880 tokens/s | about 46 tokens/s |

**CPU threads** is automatic (`0`): one for each real core. Short questions start within one or two seconds.
If long documents and long chats start too slowly in Docker, which uses the CPU only, run the API outside
Docker (see "Local development") so that it can use the graphics chip.

**Language.** Settings → *Language* is **English first**: answers are in English unless the user
asks for another language. Choose *Same as the question* when you use a model that is good at other languages.

## Services

| Service   | Image / build            | Port                | Notes                                  |
| --------- | ------------------------ | ------------------- | -------------------------------------- |
| `frontend`| Next.js 16 standalone    | `3000` (public)     | Proxies `/api/*` and `/v1/*` to backend |
| `backend` | .NET 10 + llama-server   | `127.0.0.1:5080`    | Owns the DB, auth, model lifecycle. Volume `rudraai_backend-keys` keeps people signed in after a rebuild |
| `postgres`| PostgreSQL 17            | internal 5432       | Volume `rudraai_postgres-data`          |
| llama.cpp | child process of backend | `127.0.0.1:8081`    | Started/stopped by the Model Manager    |

The inference engine runs **inside the backend container** as a child process. That is what
makes load / unload / switch atomic: the API kills the old process and spawns a new one with
the new model. The binary path is configurable (`Inference__ServerBinary`) if you later want
to move inference into a separate container or point at a GPU host.

Only the frontend port is open to the network; the backend port answers on this computer only.
`llama.cpp` is never reachable from outside. If it stops by itself, the console shows why and the next
load starts it again.

## Features

- **Dashboard** — inference state, model, token totals, host memory, recent requests (polled).
- **Chat** — streaming Markdown answers, stop and continue, search, per-session history, reasoning
  channel, knowledge toggle. Long conversations are shortened to fit the model instead of failing.
- **Models** — download from Hugging Face by name, upload, switch, delete, live server log tail.
- **Knowledge** — text/markdown documents, split into parts; the best matches (BM25) go into the prompt.
- **Workspace / Code** — pick a folder on this PC, then let the local model read, create and edit a
  real project (build mode plans first, then writes file by file). Admin-only, no shell access.
- **API keys** — create (shown once), revoke, optional per-minute rate limit.
- **Usage** — per-request tokens, duration, status; clear log.
- **Settings** — model, language, length and style of the answers, your instructions, password. Exact
  numbers (context size, threads, GPU layers, temperature, max tokens) are under *Advanced*.
- **OpenAI compatibility** — `GET /v1/models`, `POST /v1/chat/completions` (streaming and non-streaming).
- **Auth** — cookie session for the console, bearer API keys for `/v1`. Ten failed sign-ins in five
  minutes block further tries for a while, and a password change ends all other sessions.

## API

Console (cookie auth):

```
POST   /api/auth/login          { "username": "admin", "password": "admin" }
POST   /api/auth/logout
GET    /api/auth/me
GET    /api/dashboard
GET    /api/models              POST /api/models/scan | /api/models/{id}/load | /api/models/unload
GET    /api/models/status       POST /api/models/import        (multipart, field "file")
DELETE /api/models/{id}         GET  /api/models/hub?q=        (name, address or search words)
GET    /api/models/download     POST { "repo", "file", "load" }   DELETE cancels it
GET    /api/chat/sessions       POST /api/chat/sessions
GET    /api/chat/sessions/{id}  PATCH, DELETE
GET    /api/chat/search?q=
POST   /api/chat/sessions/{id}/messages    → text/event-stream
GET    /api/apikeys             POST /api/apikeys              DELETE /api/apikeys/{id}
GET    /api/knowledge           POST /api/knowledge/upload | /api/knowledge/text
DELETE /api/knowledge/{id}
GET    /api/settings            PUT /api/settings
GET    /api/usage               DELETE /api/usage

Workspace (admin cookie only — API keys are rejected):
GET    /api/workspace/root      GET /api/workspace/browse?path=
GET    /api/workspace/tree?path=        GET /api/workspace/file?path=
PUT    /api/workspace/file              (create/edit, optional expectedHash)
POST   /api/workspace/folders           POST /api/workspace/file/rename
DELETE /api/workspace/file?path=
GET    /api/workspace/changes?path=     POST /api/workspace/changes/{id}/undo
POST   /api/workspace/runs              GET /api/workspace/runs?projectPath=
GET    /api/workspace/runs/{id}         GET /api/workspace/runs/{id}/events   → text/event-stream
POST   /api/workspace/runs/{id}/plan | /approve | /cancel
```

Stream events from `/api/chat/sessions/{id}/messages`:

```
data: {"type":"reasoning","text":"..."}
data: {"type":"delta","text":"..."}
data: {"type":"done","payload":{"messageId":"...","promptTokens":37,"completionTokens":8,"durationMs":612,"finishReason":"stop","trimmed":false}}
data: {"type":"error","text":"..."}
```

`finishReason` is `length` when the answer reached the longest length set in Settings. `trimmed` is `true` when older messages
were left out because the conversation no longer fits the context.

OpenAI-compatible (bearer API key, or an admin cookie):

```powershell
$key = "rudra_..."   # create in API Keys
Invoke-RestMethod http://localhost:5080/v1/chat/completions -Method Post `
  -ContentType "application/json" -Headers @{ Authorization = "Bearer $key" } `
  -Body '{"model":"qwen3-0.6b-q4_k_m","messages":[{"role":"user","content":"Hello"}]}'
```

Supported: `messages` (text, also as content parts), `stream`, `stream_options.include_usage`,
`temperature`, `top_p`, `max_tokens` / `max_completion_tokens`, `stop`, `tools` with `tool_choice` and
`parallel_tool_calls`, and `response_format` (`json_object` or `json_schema`). No vision, no logprobs.
How well tools work depends on the loaded model: it needs a chat template that knows them.
A prompt that is too long gets `400` with code `context_length_exceeded`; a key over its limit gets `429`.

## Workspace (code agent)

The **Workspace** page turns a folder on this PC into a project the local model can read and
write. The agent only gets file operations — there is no terminal, shell or process execution.

```powershell
# Folder the agent may touch. Created once, outside the repo.
New-Item -ItemType Directory -Force C:\Users\you\Desktop\RudraProjects

# .env — mounted into the backend at /workspace
WORKSPACE_HOST_PATH=C:/Users/you/Desktop/RudraProjects
```

Restart the stack after changing it: `docker compose up -d`. The backend validates every path
against the mount, rejects `..`, absolute paths, symlinks, and protects `.git`, `node_modules`,
build output, `.env`, key files and `.rudra` (the backup/trash folder). Each project is its own
subfolder of the workspace root — the root itself is not editable, so the agent cannot wander
into a sibling project.

Two modes:

- **Edit / ask** — reads the project and applies the requested change.
- **Build project** — asks for a plan first; after you approve (and optionally edit) the file
  list it writes the files one at a time, then summarises.

Each write is backed up and logged in the **Changes** panel, where it can be undone. Runs are
queued, persisted and streamed over SSE, so refreshing or leaving the page does not stop them;
the run is re-attached when the project is reopened.

A file is only replaced when the model can see all of it, and files that were cut off are never saved
half-finished. Saving an existing file through the API needs `expectedHash`, so newer edits are not lost.

**Model requirements:** a context size of 8192 (the default) or more. With 8192 the agent can rewrite
files up to about 7 KB (fewer for tables of numbers) and only add to larger ones. Qwen3-8B Q4_K_M is the practical choice on a
16 GB host; a larger model may not fit in the Docker VM, and Qwen3-0.6B is too small for real projects.
Workspace endpoints require an **admin cookie**; bearer API keys get `401` and cannot reach files.

## Layout

```
RudraAI/
├── src/RudraAI.Api/        ASP.NET Core API (Controllers, Data, Entities, Services, Auth)
│   └── Migrations/         EF Core migrations
├── src/web/                Next.js console (app router, src/app/(app)/…)
├── tests/RudraAI.Api.Tests/ xUnit tests of the API, no database or model needed
├── models/qwen3/           Qwen3 GGUF weights — git-ignored, mounted at /models
├── models/gemma3/          Gemma 3 GGUF weights — git-ignored, mounted at /models
├── workspace/              Fallback workspace when not running in Docker (git-ignored)
├── scripts/start-model.ps1 Standalone llama-server for Windows dev (-Model path)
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

Before you commit:

```powershell
dotnet test tests/RudraAI.Api.Tests
```

```powershell
cd src/web; npx tsc --noEmit; npx eslint src; npm run build
```

## On a server

The app needs no graphics card. For a public address, put a reverse proxy with a certificate in front and
set these in `.env` before the first start:

```ini
FRONTEND_PORT=127.0.0.1:3000          # only the proxy can reach it
Auth__SecureCookie=true               # needs https, and Admin__InitialPassword on the first start
Admin__InitialPassword=…              # at least 8 characters, so admin / admin never exists
Proxy__TrustForwardedHeaders=true     # the proxy must set X-Forwarded-For itself
```

The proxy must pass streams on at once and allow large uploads and long answers. For nginx:

```nginx
client_max_body_size 8g;
location / {
    proxy_pass http://127.0.0.1:3000;
    proxy_http_version 1.1;
    proxy_buffering off;
    proxy_request_buffering off;
    proxy_read_timeout 900s;
    proxy_send_timeout 900s;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

## Configuration

Without Docker, set these as environment variables or in `.env`. In Docker, `.env` sets the values that
`.env.example` lists; the paths and ports inside the containers are fixed in `docker-compose.yml`.

| Key | Default | Meaning |
| --- | --- | --- |
| `Inference__ServerBinary` | `llama-server` | Path/name of the llama.cpp server binary |
| `Inference__ModelsDirectory` | `/models` | Folder scanned for `*.gguf` |
| `Inference__Port` | `8081` | Loopback port used by llama-server |
| `Inference__StartupTimeoutSeconds` | `180` | How long to wait for the model to load |
| `Inference__AutoLoad` | `true` | Load the last-used model on startup |
| `Inference__DefaultContextSize` | `8192` | Context size until another one is saved in Settings. Use `16384` or more for apps that send long texts |
| `Inference__Parallel` | `1` | Answers written at the same time. `2` keeps a short question from waiting for a long one, but needs more memory and, without a graphics card, can read text three times slower (Gemma 4) |
| `Inference__CacheRamMb` | `512` | Memory for remembered prompts, which makes the next answer start faster; `0` turns it off |
| `BACKEND_CPUS`, `BACKEND_MEMORY`, `BACKEND_CPU_SHARES` (`.env`) | no limit | Limits for the model on a server that also runs other programs, for example `6`, `8g` and `256` |
| `FRONTEND_PORT` | `3000` | Port of the console. `127.0.0.1:3000` accepts this computer only |
| `Admin__InitialPassword` | empty | Password of `admin`, read only when the database is empty |
| `Auth__SecureCookie` | `false` | `true` behind HTTPS |
| `Proxy__TrustForwardedHeaders` | `false` | `true` only behind your own reverse proxy that sets `X-Forwarded-For` |
| `Cors__Origins` | `http://localhost:3000` | Other web pages that may call the API, separated by commas |
| `DataProtection__KeysDirectory` | — | Folder for the keys that protect sign-in cookies (set in Docker) |
| `ConnectionStrings__Default` | — | Npgsql connection string |
| `Workspace__Root` | `/workspace` | Container path of the mounted workspace |
| `Workspace__DisplayRoot` | `C:\…\RudraProjects` | Host path shown in the UI |
| `WORKSPACE_HOST_PATH` (`.env`) | `./workspace` | Host folder bind-mounted at `/workspace` |

Runtime settings (response language, context size, GPU layers, threads, temperature, max tokens,
thinking, system prompt) are stored in `SystemSettings` and editable from the UI. Context size, GPU
layers and threads only take effect on the next model load.

## Known limitations

- **Knowledge retrieval is keyword based** (BM25), not vector search — no embedding model is
  installed, so a question must share words with the document. Documents added before this version
  keep their old, larger parts until you upload them again.
- **One model resident at a time.** Switching unloads the previous model first, which is
  deliberate for a single-GPU/16 GB host.
- **Workspace runs are model-bound.** They need an 8192-token context and are only as good as
  the loaded model; a full build runs at the model's token rate (~6 tok/s for Qwen3-8B on a laptop CPU).
- Token counts for streamed answers come from llama.cpp's `usage` chunk; when absent they are estimated.
- HTTP only. Put a TLS-terminating reverse proxy in front (see "On a server").
- Settings saved by an older version are kept. If **Context size** still says 2048, raise it to 8192 for
  long conversations, Chithii (or any app that sends long instructions) and the Workspace.
- Default credentials are `admin` / `admin` until changed — do not expose the console
  publicly with them.
