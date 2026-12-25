# Workspace / Code Agent — Design

**Status:** Draft for approval
**Date:** 2026-11-13
**Scope:** New `Workspace` section in Rudra AI: pick a folder, browse/edit files, and command the local model to create or re-edit a project using file read/write actions only.

---

## 1. Context

Rudra AI currently offers chat, models, knowledge and API keys. The backend runs in Docker and is only mounted `./models` and `./logs`, so it cannot see host folders. Chat is plain text through `llama-server`; there is no file API, editor, or agent loop.

The user wants:

- Pick a folder on the PC from the web app.
- Command the local model to generate a full project in that folder.
- The model reads and writes files, and can re-edit them afterwards.
- Mostly code-editor style features.
- **No CLI / shell execution.** File read/write only.

## 2. Goals

1. A workspace root mounted into the backend container and browsable from the UI.
2. A safe file API: browse, read, write, create, rename, delete, search.
3. A live code editor with a file tree, dirty-state guard, and change log with undo.
4. An agent loop that turns model output into validated file actions, streams progress, and can be cancelled and resumed visually.
5. A plan-first **Build project** mode: the model proposes a file plan, the user approves it, then files are generated one at a time.
6. Manual edits and agent edits share the same backup/change-log/undo path.

## 3. Non-goals

- Terminal, shell, process execution, package install, build/dev-server launch.
- Git operations, branch management, committing.
- Running code or previewing a dev server inside the app.
- Native OS folder picker. A browser cannot hand the server a host path.
- Multi-user or shared workspaces. Admin-only for this version.
- LSP, autocomplete, go-to-definition, diagnostics.
- Uploading/downloading arbitrary files.

## 4. Hard constraints

| Constraint | Consequence |
|---|---|
| Backend runs in Docker | Only folders bind-mounted into the container are visible. |
| One workspace root | Selecting a folder outside the root requires changing `.env` and restarting. |
| No shell | Agent grammar has no command action; the service never calls `Process`. |
| Sensitive host filesystem | Cookie + Admin only; API keys are rejected. Deny list and path containment enforced server-side. |
| Qwen3-8B ≈ 6 tok/s | Generate file-by-file, persist every step, and keep runs alive after the browser disconnects. |
| Context 2048 is too small | Workspace requires a coding context of 8192 and a workspace-specific output budget. |

## 5. Decisions

| Area | Decision |
|---|---|
| Workspace root | `C:\Users\softifybd\Desktop\RudraProjects` on host, mounted at `/workspace` in the backend. Configurable via `WORKSPACE_HOST_PATH`. |
| Agent protocol | Tagged text actions (`LIST`, `READ`, `WRITE`, `APPEND`, `MKDIR`, `MOVE`, `DELETE`, `SEARCH`, `PLAN`, `DONE`) parsed server-side. Works with Qwen3 and Gemma; no native tool calling. |
| Build mode | Plan first → user approves → write files one by one → review/fix pass → `DONE`. |
| Editor | CodeMirror 6 via `@uiw/react-codemirror`. |
| Writes | Direct, with backup, change log and undo. Plan approval is the gate; no per-file diff approval. |
| Run execution | Background worker + DB-persisted steps + SSE live stream. Survives page navigation and reconnect. |
| Auth | Cookie scheme + `Admin` role only. API-key requests get 401. |
| Model | Qwen3-8B is the practical coding model; context 8192 for workspace runs. |

## 6. Architecture

```
Browser (Next.js)
  /workspace
    ├── project picker / file tree
    ├── CodeMirror editor
    ├── change log + undo
    └── agent panel (prompt, plan, live steps, cancel)
        │  REST + SSE
        ▼
ASP.NET API
  WorkspaceController
    ├── WorkspaceFileService  (safe path resolution, read/write, backups)
    ├── WorkspaceAgentService (prompt assembly, action parser, loop)
    ├── WorkspaceRunRegistry  (live events, cancellation, plan approval)
    └── WorkspaceRunWorker    (BackgroundService queue)
        │
        ├── RudraDbContext (runs, steps, changes)
        └── LlamaClient (existing OpenAI-compatible client)
              │
              ▼
        llama-server (Qwen3-8B, ctx 8192)
```

### 6.1 Folder model

The only mount is the workspace root:

```yaml
# docker-compose.yml
volumes:
  - ./models:/models
  - ./logs:/app/logs
  - ${WORKSPACE_HOST_PATH:-./workspace}:/workspace
environment:
  Workspace__Root: /workspace
  Workspace__DisplayRoot: ${WORKSPACE_HOST_PATH:-./workspace}
```

`.env`:

```
WORKSPACE_HOST_PATH=C:/Users/softifybd/Desktop/RudraProjects
```

The folder is created on the host before first run if missing. Docker Desktop creates a missing bind-mount directory as root-owned on Linux; the README documents:

```powershell
New-Item -ItemType Directory -Force C:\Users\softifybd\Desktop\RudraProjects
```

"Select folder" is a server-side folder browser over this root, not a native OS dialog. The picker can create a new empty project folder. A project is any first-level folder (or a subfolder) under the root; the UI stores recent projects in `localStorage`, but every path is re-validated server-side.

## 7. Safe path resolution

`WorkspaceFileService` is the only component allowed to touch disk.

### 7.1 Resolution algorithm

1. Reject null/empty, absolute paths, drive letters, UNC paths, and any segment equal to `..`.
2. Normalize `\` to `/`, collapse duplicate separators, strip leading `./`, trim whitespace.
3. Join with the workspace root and call `Path.GetFullPath`.
4. Assert the result is the root itself or starts with `root + Path.DirectorySeparatorChar` (ordinal).
5. Walk each existing segment and reject symlinks/reparse points (`FileSystemInfo.LinkTarget` / `ResolveLinkTarget`). Never follow a link.
6. Re-assert containment after resolving the parent directory for create/write operations.

### 7.2 Deny rules

Denied if any path segment matches (case-insensitive):

- `.git`, `.svn`, `.hg`
- `node_modules`, `bin`, `obj`, `dist`, `build`, `.next`, `__pycache__`, `.venv`, `venv`, `vendor`
- `.rudra` (internal backups, changelog, trash)
- `.ssh`, `.aws`, `.gnupg`
- `.env` and `.env.*`
- files ending in `.pem`, `.key`, `.pfx`, `.p12`, `.keystore`, `id_rsa*`, `.git-credentials`, `.npmrc`

Reading or writing a denied path returns `400` with a clear message. The UI hides denied entries.

### 7.3 Binary and size limits

- Reads are capped at `MaxReadChars` (200,000 chars ≈ 200 KB).
- A NUL byte in the first 8 KB marks the file binary; return `415` ("Binary files are not supported").
- Writes are capped at `MaxFileBytes` (1 MB).
- Tree listings are capped at `MaxTreeEntries` (2,000) and return a `truncated` flag.

## 8. File operations

| Operation | Behavior |
|---|---|
| List directory | Immediate children only; directories first; hidden/denied filtered; returns name, type, size, modified. |
| Read file | UTF-8 text, metadata, and SHA-256 hash used for optimistic concurrency. |
| Write file | Creates parent dirs if missing; writes to a temp file in the same directory then atomically replaces; records a change and a backup of the previous content. |
| Append | Appends text; used by the agent for files larger than one model response. |
| Create directory | `MKDIR`, idempotent. |
| Rename / move | Both source and destination validated; refuses to overwrite an existing destination. |
| Delete | Moves the file to `.rudra/trash/{changeId}/{path}` rather than unlinking; undo restores it. |
| Search | Case-insensitive text search across the project, skipping denied/binary/oversized files, capped at 100 hits. |

All mutating operations return the resulting `WorkspaceChange`.

## 9. Change log and undo

`WorkspaceChange` row per mutation:

- `Kind`: `Create`, `Update`, `Delete`, `Rename`, `ManualUpdate`
- `Path`, `PreviousPath`, `BackupPath`
- `BeforeHash`, `AfterHash`, `Bytes`
- `RunId` (null for manual edits), `UserId`, `CreatedAt`

Backups live under `/workspace/.rudra/backups/{changeId}/...`; deleted files under `/workspace/.rudra/trash/{changeId}/...`. `.rudra` is denied to the model and hidden from the tree.

Undo:

- `Update`/`ManualUpdate` → restore backup content.
- `Create` → delete the file if its hash still matches `AfterHash`; otherwise refuse ("file changed since").
- `Delete` → restore from trash.
- `Rename` → move back.

Undo itself writes a new `WorkspaceChange` (`Update`), so it is redoable by undoing the undo. Retention: keep the latest 500 changes per project; older backups are pruned by the worker on startup.

## 10. Agent protocol

### 10.1 Grammar

The model replies with exactly **one** action per turn. Everything is line-oriented and case-insensitive for the action name.

Simple action:

```
ACTION: LIST
PATH: src
```

Write action (content ends at a sentinel line):

```
ACTION: WRITE
PATH: src/app.js
CONTENT:
console.log("hello");
<<<END>>>
```

Plan action:

```
ACTION: PLAN
FILES:
- index.html | page shell
- styles.css | layout and theme
- app.js | todo state and rendering
<<<END>>>
```

Done action:

```
ACTION: DONE
SUMMARY: Built a three-file todo app and verified the file tree.
```

Supported actions:

| Action | Fields | Result |
|---|---|---|
| `LIST` | `PATH` | Directory entries |
| `READ` | `PATH` | File content (truncated if large) |
| `WRITE` | `PATH`, `CONTENT` | Create/overwrite file |
| `APPEND` | `PATH`, `CONTENT` | Append to file |
| `MKDIR` | `PATH` | Create directory |
| `MOVE` | `PATH`, `TO` | Rename/move |
| `DELETE` | `PATH` | Move to trash |
| `SEARCH` | `QUERY`, optional `PATH` | Text hits |
| `PLAN` | `FILES` | Build plan (build mode only) |
| `DONE` | `SUMMARY` | End run |

### 10.2 Parser rules

- Tolerate Markdown fences around the action.
- Accept `ACTION: X`, `ACTION=X`, and a bare `X` on the first non-empty line.
- Strip backticks, quotes and leading `./` from paths; normalize `\` to `/`.
- Reject absolute paths and `..` before execution.
- `WRITE`/`APPEND` require a line equal to `<<<END>>>`; a missing sentinel means the response was truncated and is treated as a parse failure.
- The parser returns either one `WorkspaceAction` or a `ParseError` with a short reason.

### 10.3 Failure handling

- First parse failure: re-prompt the model with the exact grammar and the error ("your reply was cut off / missing ACTION line").
- Second failure: retry once more with temperature 0 and a minimal reminder.
- Third failure: stop the run with status `Failed`, keep all files already written, and surface the raw reply in the step log.
- Any action runtime error (denied path, read failure) is fed back as an observation so the model can correct itself; it does not crash the run.
- Duplicate consecutive `WRITE` to the same path with identical content is skipped and reported to the model to avoid loops.
- A run stops after `MaxSteps` (200) or `MaxRunMinutes` (90).

## 11. Run lifecycle

States: `Queued → Planning → AwaitingPlanApproval → Running → Completed | Failed | Cancelled`.

`WorkspaceRunWorker` is a `BackgroundService` reading run ids from a `Channel<Guid>`:

1. Resolve and validate the project path.
2. Acquire a per-project lock (one active run per project).
3. Load settings and assert a model is loaded; wait for readiness via `LlamaServerManager.WaitUntilReadyAsync`.
4. **Build mode:** request `PLAN`, parse it, persist it, set `AwaitingPlanApproval`, and wait on a `TaskCompletionSource` held by `WorkspaceRunRegistry` (60-minute timeout).
5. **Run mode:** loop — assemble prompt → stream model reply → parse action → execute → persist step → emit event → repeat until `DONE`.
6. Always release the project lock and mark a terminal status.

On API startup, any run left in `Queued`/`Planning`/`Running` is marked `Failed` with "Interrupted by restart". Files already written remain and are undoable.

### 11.1 Events

`GET /api/workspace/runs/{id}/events` streams SSE:

```json
{ "type": "state", "payload": { "status": "Running" } }
{ "type": "delta", "text": "..." }
{ "type": "action", "payload": { "kind": "WRITE", "path": "src/app.js", "bytes": 812 } }
{ "type": "observation", "text": "OK: wrote src/app.js (812 bytes)" }
{ "type": "file", "payload": { "path": "src/app.js", "changeId": "..." } }
{ "type": "plan", "payload": { "files": [ ... ] } }
{ "type": "error", "text": "..." }
{ "type": "done", "payload": { "status": "Completed", "steps": 12 } }
```

On connect, the endpoint replays persisted steps (`index > Last-Event-ID`) then subscribes live, so a reconnect or a page refresh loses nothing. `WorkspaceRunRegistry` keeps a bounded ring buffer of recent events and a per-run subscriber list; it also holds the cancellation source and plan-approval source.

## 12. Plan-first build mode

1. User picks a project folder, types "build a todo app with plain HTML/CSS/JS", selects **Build project**, and starts.
2. Model receives a planning prompt and returns one `PLAN` action with 3–20 files.
3. UI shows the plan as a checklist with file names and purposes plus **Start build** and **Cancel**.
4. On approval, the worker writes the plan into the run prompt and begins generating each file in order.
5. Before each file the prompt contains the tree, the plan with `[x]`/`[ ]`, and the last 3 observations.
6. After all files, the model gets a review turn: it may `READ` a generated file and `WRITE` a fix, or answer `DONE`.
7. `DONE` marks the run complete; the UI refreshes the tree and opens the first generated file.

The plan is editable before approval (rename/remove/reorder entries). Editing is a UI-only transformation stored back to the run.

## 13. Prompt assembly and context budget

System prompt (fixed):

- Role: local workspace coding agent.
- Root and current project.
- Hard rules: one action per turn, exact grammar, relative paths only, no shell, no denied paths, never invent file contents, prefer small files.
- Grammar reference and the `<<<END>>>` sentinel.
- Write complete, runnable files; no placeholders like "rest of code here".
- After `DONE`, stop.

User prompt per turn:

```
PROJECT: todo-app
TREE (truncated to 4,000 chars):
todo-app/
  index.html
  styles.css
PLAN:
[x] index.html
[ ] styles.css
[ ] app.js
RECENT:
- wrote index.html (612 bytes)
- read styles.css (310 bytes)
OBSERVATION: ...
NEXT ACTION:
```

Budget rules:

- Keep the tree snapshot ≤ 4,000 chars.
- Keep the plan full (it is small).
- Keep only the last 3 observations, each ≤ 2,000 chars.
- Never send full previously written files back; let the model `READ` when it needs one.
- Reserve 25% of the context for the reply.

Workspace sampling: `temperature 0.2`, `top_p 0.9`, `max_tokens 4096`, thinking disabled.

## 14. Model and settings

Workspace endpoints use their own inference profile so chat settings don't affect code generation:

| Setting | Default |
|---|---|
| `Workspace__MaxOutputTokens` | 4096 |
| `Workspace__Temperature` | 0.2 |
| `Workspace__TopP` | 0.9 |
| `Workspace__RequiredContextSize` | 8192 |

If the loaded model's context is below 8192, the UI shows a warning and the run still proceeds with a reduced tree/observation budget. The Settings page gets a **Coding context** field (default 8192) and a **Reload for coding** action that restarts `llama-server` with that context. 8192 with Qwen3-8B Q4_K_M fits the current 7.6 GB Docker limit (≈5.0 GB weights + KV cache).

Gemma 3 12B can run the same grammar but remains too tight/slow on this machine; the UI marks it "slow for coding" when selected.

## 15. Data model

New entities and one migration (`AddWorkspace`):

```csharp
WorkspaceRun
  Id, UserId?, ProjectPath, Prompt, Mode (Chat|Build),
  Status, PlanJson?, ModelSlug?, Error?,
  PromptTokens, CompletionTokens,
  CreatedAt, StartedAt?, CompletedAt?
  ICollection<WorkspaceStep> Steps

WorkspaceStep
  Id, RunId, Index, Kind, Path?, Summary, Detail?,
  CreatedAt
  // index unique within run

WorkspaceChange
  Id, UserId?, RunId?, ProjectPath, Path, PreviousPath?,
  Kind, BackupPath?, BeforeHash?, AfterHash?, Bytes,
  CreatedAt
```

Indexes: `WorkspaceStep(RunId, Index)` unique; `WorkspaceRun(ProjectPath, CreatedAt)`; `WorkspaceChange(ProjectPath, CreatedAt)`.

## 16. API surface

All routes require the `WorkspaceAdmin` policy: cookie authentication + `Admin` role. The `ApiKey` scheme is deliberately excluded, so programmatic keys cannot reach the filesystem.

### Files

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/api/workspace/root` | Root display path, exists, writable, limits |
| `GET` | `/api/workspace/browse?path=` | Folder picker: child directories |
| `POST` | `/api/workspace/folders` | Create a project folder |
| `GET` | `/api/workspace/tree?path=` | File tree for a project |
| `GET` | `/api/workspace/file?path=` | Read file + hash |
| `PUT` | `/api/workspace/file` | Write file (optional `expectedHash`) |
| `POST` | `/api/workspace/file/rename` | Rename/move |
| `DELETE` | `/api/workspace/file?path=` | Move file to trash |
| `GET` | `/api/workspace/search?path=&q=` | Text search |
| `GET` | `/api/workspace/changes?path=` | Change log |
| `POST` | `/api/workspace/changes/{id}/undo` | Undo a change |

### Runs

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/workspace/runs` | `{ projectPath, prompt, mode }` → enqueue |
| `GET` | `/api/workspace/runs?projectPath=` | Run history |
| `GET` | `/api/workspace/runs/{id}` | Run + steps |
| `GET` | `/api/workspace/runs/{id}/events` | SSE stream |
| `POST` | `/api/workspace/runs/{id}/plan` | Replace the pending plan |
| `POST` | `/api/workspace/runs/{id}/approve` | Approve plan and start build |
| `POST` | `/api/workspace/runs/{id}/cancel` | Cancel |

Error shape follows the existing controllers: `{ "message": "..." }` with `400/403/404/409/413/415/500`.

## 17. Authorization

```csharp
options.AddPolicy("WorkspaceAdmin", policy => policy
    .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
    .RequireAuthenticatedUser()
    .RequireRole("Admin"));
```

An API-key request carries no cookie, so it fails with 401. The middleware order stays unchanged. The nav item is hidden for non-admin users, but the API is the real gate.

## 18. Frontend

### 18.1 Route and shell

- New route `src/app/(app)/workspace/page.tsx`.
- Add `{ href: "/workspace", label: "Workspace", icon: "code" }` to the Workspace nav group in `Shell.tsx` (new `code` icon in `ui.tsx`).

### 18.2 Layout

```
┌──────────────────────────────────────────────────────────────┐
│ Workspace · C:\Users\...\RudraProjects     [Open folder] [New]│
├──────────────┬───────────────────────────────┬───────────────┤
│ file tree    │ editor tabs                   │ agent panel   │
│ (collapsible)│ CodeMirror                    │ prompt        │
│              │                               │ mode toggle   │
│              │                               │ plan checklist│
│              │                               │ live steps    │
│              │                               │ cancel        │
├──────────────┴───────────────────────────────┴───────────────┤
│ change log · undo · status bar · cursor position              │
└──────────────────────────────────────────────────────────────┘
```

Behavior:

- **Open folder** opens a modal directory browser over the workspace root; **New folder** creates one.
- File tree loads lazily by directory; clicking a file opens a tab.
- Tabs track dirty state; switching away from a dirty tab asks before discarding. `beforeunload` guards the whole page.
- `Ctrl/Cmd+S` saves the active tab; saves use `expectedHash` and surface a conflict if the file changed underneath.
- The editor is read-only while an agent run is active in that project, preventing conflicting edits. A banner explains why.
- Agent panel stream renders actions and observations; generated files highlight in the tree.
- The change log lists time, kind, path, and bytes, with an undo button and a before/after diff.
- Empty states: no project selected, empty folder, model not loaded, model loading, run active.

### 18.3 Dependencies

```
@uiw/react-codemirror
@codemirror/lang-javascript
@codemirror/lang-html
@codemirror/lang-css
@codemirror/lang-json
@codemirror/lang-markdown
@codemirror/lang-python
@codemirror/theme-one-dark
diff
```

A single light/dark CodeMirror theme matched to the existing palette; no Monaco.

## 19. Configuration

`WorkspaceOptions` bound from `Workspace`:

| Key | Default | Meaning |
|---|---|---|
| `Root` | `/workspace` | Container path for the workspace |
| `DisplayRoot` | `C:\Users\softifybd\Desktop\RudraProjects` | Path shown in the UI |
| `MaxFileBytes` | 1,048,576 | Max write size |
| `MaxReadChars` | 200,000 | Max read size |
| `MaxTreeEntries` | 2,000 | Tree cap |
| `MaxSteps` | 200 | Actions per run |
| `MaxFilesPerBuild` | 60 | Files per plan |
| `MaxRunMinutes` | 90 | Run wall-clock cap |
| `PlanApprovalMinutes` | 60 | How long a plan waits |
| `MaxOutputTokens` | 4,096 | Workspace reply budget |
| `Temperature` | 0.2 | Workspace sampling |
| `TopP` | 0.9 | Workspace sampling |
| `RequiredContextSize` | 8,192 | Warning threshold |

Program.cs binds options, registers `WorkspaceFileService` (scoped), `WorkspaceAgentService` (scoped), `WorkspaceRunRegistry` (singleton), and `WorkspaceRunWorker` (hosted service), and adds the `WorkspaceAdmin` policy.

## 20. Safety summary

- No `Process`, `ProcessStartInfo`, or shell invocation anywhere in workspace code.
- Every path validated against the root after normalization; symlinks rejected.
- Deny list for VCS, dependencies, build output, secrets and internal backups.
- API-key auth rejected; Admin cookie only.
- Binary and oversized files refused.
- Every mutation backed up and undoable.
- One active run per project; runs cancellable; hard step/time caps.
- The agent can delete files, but only into `.rudra/trash` with a change record, and undo restores them.

## 21. Failure modes and handling

| Failure | Handling |
|---|---|
| Model not loaded / loading | Run waits for readiness; UI shows loading state; timeout surfaces as a run error. |
| Model returns malformed action | Retry twice with the grammar, then fail the run and keep files. |
| Reply truncated mid-file | Missing `<<<END>>>` → retry with "write a smaller file / use APPEND". |
| Model targets a denied path | Observation explains the denial; model retries with another path. |
| Disk full / write error | Action fails, observation returned, run continues; repeated failures stop the run. |
| Browser disconnect | Run continues; SSE reconnect replays persisted steps. |
| API restart mid-run | Startup sweep marks the run `Failed`; files remain and are undoable. |
| Concurrent manual edit | Editor save uses `expectedHash`; mismatch returns `409` with both hashes. |
| Plan never approved | Timeout cancels the run after 60 minutes. |

## 22. Testing plan

### 22.1 Unit tests (new `tests/RudraAI.Api.Tests`, xUnit)

`SafePathTests`:

- `../`, `..\`, encoded traversal, absolute Windows path, UNC path, drive letter → rejected.
- Denied segment (`.git`, `node_modules`, `.env`) → rejected.
- Symlink pointing outside root → rejected.
- Valid nested path and root itself → accepted.
- Rename destination outside root → rejected.

`ActionParserTests`:

- Each action parses with LF and CRLF line endings.
- Markdown fences, backticks, extra whitespace → tolerated.
- Missing `<<<END>>>` → parse error.
- Multiple actions in one reply → first action used, rest ignored, warning recorded.
- Plan with comments parses into ordered file entries.

`PromptBudgetTests`:

- Tree truncation, observation window, context reserve.

### 22.2 Manual end-to-end

1. Create `RudraProjects\todo-app` from the UI.
2. Ask: "Build a todo app with plain HTML, CSS and JS." Approve the plan.
3. Confirm files appear, tree updates, steps stream, run completes.
4. Ask: "Add a dark mode toggle." Confirm only relevant files change.
5. Undo a write; confirm content returns.
6. Cancel a run mid-build; confirm it stops and files remain.
7. Attempt `../../Windows/win.ini` and `.env` reads; confirm 400.
8. Call an endpoint with an API key; confirm 401.
9. Refresh during a build; confirm steps replay and the run continues.
10. Save a file in the editor while no run is active; confirm change log and undo.

### 22.3 Build checks

- `dotnet build src/RudraAI.Api/RudraAI.Api.csproj`
- `dotnet test tests/RudraAI.Api.Tests`
- `npm run build` in `src/web`
- `docker compose build` and `docker compose up -d`
- Migration applies cleanly to the existing database.

## 23. Implementation phases

1. **Foundation** — `WorkspaceOptions`, compose mount, `SafePathResolver` + `WorkspaceFileService`, browse/read/write/rename/delete/search endpoints, change log + undo, unit tests.
2. **Agent core** — action models + parser, prompt assembler, `WorkspaceAgentService`, run/step/change entities + migration, registry + worker + SSE, cancel.
3. **UI** — workspace route, folder picker, file tree, CodeMirror tabs, dirty guard, change log, agent panel, nav item.
4. **Build mode** — plan prompt, plan approval/editing, file-by-file generation, review pass, limits.
5. **Hardening** — error surfaces, context warning + reload action, retention/pruning, README, full manual verification.

## 24. Acceptance criteria

- An admin can create a folder under the workspace root from the UI and see it in the tree.
- "Build project" produces a working multi-file project from a single prompt, file by file, with a visible plan and live progress.
- Follow-up prompts can read and re-edit generated files.
- No endpoint or agent action can read/write outside the workspace root, into a denied path, or via a symlink.
- API-key requests are rejected with 401.
- Every agent and manual write appears in the change log and can be undone.
- Cancelling a run stops generation within a few seconds; files already written survive.
- Refreshing the page during a run does not lose progress or steps.
- `dotnet build`, `dotnet test`, and `npm run build` pass; the stack starts with `docker compose up -d`.

## 25. Risks

| Risk | Mitigation |
|---|---|
| 8B model produces malformed actions | Strict grammar, retries, observations, low temperature, small files. |
| Long builds feel hung | Persistent steps, SSE progress, per-file completion, cancel button, elapsed time. |
| Windows bind-mount permissions | Backend runs as root in the container; README documents folder creation. |
| Context overflow on large trees | Tree truncation, `LIST`/`SEARCH` actions, observation window. |
| Agent deletes something important | Trash + change log + undo; denied `.rudra`; Admin-only. |
| Scope creep into shell/git | Explicit non-goals; no process APIs in workspace code. |
