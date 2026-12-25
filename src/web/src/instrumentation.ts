const MAX_UPLOAD_MS = 6 * 60 * 60 * 1000;

/**
 * Node cuts off a request that takes longer than five minutes to arrive, which a large model file
 * easily does. Next.js has no setting for this, so it is changed on the server when the first request comes in.
 */
export async function register() {
  if (process.env.NEXT_RUNTIME !== "nodejs") return;

  const { subscribe } = await import("node:diagnostics_channel");
  subscribe("http.server.request.start", (message) => {
    (message as { server: { requestTimeout: number } }).server.requestTimeout = MAX_UPLOAD_MS;
  });
}
