# Rudra AI

Self-hosted AI platform: **ASP.NET Core + llama.cpp (C++) + Next.js + PostgreSQL**.
No Python in the runtime path.

## Stack

| Layer     | Technology                          | Port |
| --------- | ----------------------------------- | ---- |
| Frontend  | Next.js (App Router, TS, Tailwind)   | 3000 |
| Backend   | ASP.NET Core Web API (.NET 10)       | 5080 |
| Inference | llama.cpp `llama-server` (Vulkan/CPU)| 8081 |
| Database  | PostgreSQL 17 (Docker)               | 5432 |

All services bind to loopback only. `llama-server` must never be exposed publicly;
the backend is the single public entry point.

## Layout

```
RudraAI/
├── src/
│   ├── RudraAI.Api/        ASP.NET Core Web API
│   └── web/                Next.js frontend
├── models/qwen3/           GGUF weights (git-ignored, never in images)
├── inference/              llama.cpp binaries/assets (reserved)
├── scripts/                helper scripts
├── data/ backups/ logs/    runtime data (git-ignored)
└── .env                    local secrets (git-ignored)
```

## Prerequisites (already installed)

Git 2.56 · .NET SDK 10.0.403 · Node 26.13 · npm 12.2 · Docker 29.9 + Compose v5.6 · WSL 3.0.5 · VS Code 1.145 · llama.cpp build 12242 (Vulkan)

## Running

**1. Database** (container `rudraai-postgres`, auto-restarts)

```powershell
docker start rudraai-postgres   # if not already running
```

**2. Inference**

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\start-model.ps1
```

Model: `models/qwen3/Qwen3-0.6B-Q4_K_M.gguf` (378 MB, Q4_K_M, 0.6B params).
Served at `http://127.0.0.1:8081` with OpenAI-compatible `/v1/models` and `/v1/chat/completions`.

**3. Backend**

```powershell
cd src/RudraAI.Api
dotnet run --urls http://localhost:5080
```

**4. Frontend**

```powershell
cd src/web
npm run dev
```

## Database schema

Created by `Migrations/…_InitialCreate`, applied to PostgreSQL:

| Table           | Purpose                                              |
| --------------- | ---------------------------------------------------- |
| `Users`         | Admin + user accounts (email, password hash, role)     |
| `ApiKeys`       | SHA-256 hashed keys, prefix, rate limit, revocation    |
| `Models`        | GGUF registry: slug, path, quantization, defaults      |
| `ChatSessions`  | Conversation header (user, model, title)               |
| `ChatMessages`  | Messages + `reasoning_content` + token counts          |
| `UsageLogs`     | Per-request tokens, duration, status code              |
| `SystemSettings`| Runtime key/value settings                             |

Migrations (tool already installed globally as `dotnet-ef`):

```powershell
cd src/RudraAI.Api
dotnet ef migrations add <Name>
dotnet ef database update
```

`GET http://localhost:5080/health` → `{ status, service, database, time }` (503 when the DB is down).

## Secrets

`.env` holds the generated PostgreSQL password and the EF Core connection string
(`ConnectionStrings__Default`). It is git-ignored. Do not commit or paste it anywhere.

## Gotchas learned on this machine

- **Qwen3 thinking mode is on by default.** Responses come back with an empty
  `content` and the text inside `reasoning_content`. Send
  `"chat_template_kwargs": { "enable_thinking": false }` to get a direct answer,
  or surface the reasoning as a separate "thinking" stream in the UI.
- `Start-Process` cannot resolve the `llama-server` alias or `npm` shim directly.
  Use the full exe path, or `npm.cmd`.
- EF Core 11 targets `net11.0`; on .NET 10 pin EF packages to `10.0.*`.
- The winget llama.cpp package installs the **Vulkan** build (works on Intel Iris Xe
  with CPU fallback), not the plain CPU build.

## Machine

i5-1145G7 (4C/8T) · Intel Iris Xe · **16 GB RAM** · 208 GB free
