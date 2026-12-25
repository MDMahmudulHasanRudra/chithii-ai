export const API_BASE = process.env.NEXT_PUBLIC_API_BASE ?? "";

const UNREACHABLE = "Cannot reach the server. Check your connection and that Rudra AI is running.";

export class ApiError extends Error {
  /** HTTP status, or 0 when the server could not be reached. */
  status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = "ApiError";
    this.status = status;
  }
}

/** A message that can be shown to the user, whatever was thrown. */
export function errorText(error: unknown, fallback = "Something went wrong. Try again."): string {
  return error instanceof Error && error.message ? error.message : fallback;
}

type Body = Record<string, unknown>;
type ApiInit = RequestInit & { json?: Body };

let signedOutHandler: (() => void) | null = null;

/**
 * Called when a request says the session has ended. The shell registers the router here, so
 * the user gets to the sign-in page without a full page load. Returns a function to undo it.
 */
export function onSignedOut(handler: () => void): () => void {
  signedOutHandler = handler;
  return () => {
    if (signedOutHandler === handler) signedOutHandler = null;
  };
}

/** Like fetch, with the session cookie and readable errors. Rejects when the status is not 2xx. */
export async function apiFetch(path: string, init: ApiInit = {}): Promise<Response> {
  const { json, headers: given, ...rest } = init;

  const headers = new Headers(given);
  if (json !== undefined && !headers.has("Content-Type")) {
    headers.set("Content-Type", "application/json");
  }

  let response: Response;
  try {
    response = await fetch(`${API_BASE}${path}`, {
      ...rest,
      credentials: "include",
      headers,
      body: json !== undefined ? JSON.stringify(json) : rest.body,
      cache: "no-store",
    });
  } catch (error) {
    // The caller cancelled it: let the AbortError through unchanged.
    if (rest.signal?.aborted) throw error;
    throw new ApiError(0, UNREACHABLE);
  }

  if (response.status === 401 && !path.startsWith("/api/auth")) {
    if (signedOutHandler) signedOutHandler();
    else if (typeof window !== "undefined") window.location.replace("/login");
    throw new ApiError(401, "Your session has ended. Sign in again.");
  }

  if (!response.ok) throw new ApiError(response.status, await readError(response));
  return response;
}

export async function api<T>(path: string, init: ApiInit = {}): Promise<T> {
  const response = await apiFetch(path, init);
  if (response.status === 204) return undefined as T;

  let text: string;
  try {
    text = await response.text();
  } catch (error) {
    if (init.signal?.aborted) throw error;
    throw new ApiError(0, UNREACHABLE);
  }

  if (!text) return undefined as T;

  try {
    return JSON.parse(text) as T;
  } catch {
    throw new ApiError(response.status, "The server sent an answer that could not be read.");
  }
}

async function readError(response: Response): Promise<string> {
  try {
    const body = await response.json();
    // ASP.NET validation errors keep the useful part in "errors".
    const invalid = body?.errors && Object.values(body.errors as Record<string, unknown>).flat()[0];
    const message = body?.message ?? body?.error?.message ?? invalid ?? body?.title;
    if (typeof message === "string" && message) return message;
  } catch {
    /* not JSON */
  }

  if (response.status === 413) return "This is too large to send.";
  if (response.status === 429) return "Too many requests. Wait a moment, then try again.";
  // The web server answers 500 in plain text when it cannot reach the API behind it.
  if (response.status >= 500) {
    return `The API is not responding (${response.status}). Check that it is running, then try again.`;
  }
  return `The request failed (${[response.status, response.statusText].filter(Boolean).join(" ")}).`;
}

export function formatBytes(bytes: number): string {
  if (!bytes) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"];
  const exponent = Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1);
  return `${(bytes / 1024 ** exponent).toFixed(exponent === 0 ? 0 : 1)} ${units[exponent]}`;
}

export function formatDate(value?: string | null): string {
  if (!value) return "—";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "—" : date.toLocaleString();
}

export function relativeTime(value?: string | null): string {
  if (!value) return "—";
  const diff = Date.now() - new Date(value).getTime();
  const minutes = Math.floor(diff / 60_000);
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${minutes}m ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours}h ago`;
  return `${Math.floor(hours / 24)}d ago`;
}
