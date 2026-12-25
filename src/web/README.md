# Rudra AI console

The web interface of Rudra AI: chat, models, knowledge, API keys, usage, settings and the code workspace.
Next.js 16 (App Router), React 19 and Tailwind CSS 4. How to run the whole platform is in the
[main README](../../README.md).

## Develop

Start the API first (it listens on `http://localhost:5080`), then:

```bash
npm ci
npm run dev        # http://localhost:3000
```

Before you commit:

```bash
npx next typegen   # once, creates the route types that tsc needs
npx tsc --noEmit
npx eslint src
npm run build
```

## How it fits together

- The browser only talks to this server. `next.config.ts` forwards `/api/*` and `/v1/*` to the API.
- `BACKEND_INTERNAL_URL` is the address of the API. It is read **at build time**. Default:
  `http://localhost:5080`; the Dockerfile sets `http://backend:8080`.
- `NEXT_PUBLIC_API_BASE` makes the browser call another address directly. Leave it empty normally.
- Pages and scripts are compressed. Streamed answers are not: the API marks them `no-transform`, because
  compression would hold them back. A reverse proxy in front must not buffer `text/event-stream` either.

| Path | What is there |
|---|---|
| `src/app/(app)/` | Pages behind the sign-in |
| `src/components/Shell.tsx` | Menu, sign-in check and the model status that pages read with `useInferenceStatus()` |
| `src/components/chat/` | Chat: streaming, Markdown, conversation list |
| `src/components/ui.tsx` | Shared buttons, inputs, icons and cards |
| `src/lib/api.ts` | `api()` and `apiFetch()`: requests with the session cookie and readable errors |
| `src/app/globals.css` | Design tokens and Markdown styles |
