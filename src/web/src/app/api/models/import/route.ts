import http from "node:http";
import https from "node:https";
import { Readable } from "node:stream";
import type { ReadableStream } from "node:stream/web";

// A rewrite passes on only `proxyClientMaxBodySize` of a body and keeps it in memory. This route
// wins over the rewrite and streams the model file to the API instead. It does not use fetch(),
// which gives up when the API has not answered after five minutes: too short for a large model.
const target = new URL("/api/models/import", process.env.BACKEND_INTERNAL_URL ?? "http://localhost:5080");

export async function POST(request: Request) {
  const headers: Record<string, string> = {};
  for (const name of ["content-type", "content-length", "cookie", "authorization"]) {
    const value = request.headers.get(name);
    if (value) headers[name] = value;
  }

  return new Promise<Response>((resolve) => {
    const failed = () =>
      resolve(Response.json({ message: "The upload to the API failed. Try again." }, { status: 502 }));

    const upstream = (target.protocol === "https:" ? https : http).request(
      target,
      { method: "POST", headers, signal: request.signal },
      (answer) => {
        const chunks: Buffer[] = [];
        answer.on("data", (chunk: Buffer) => chunks.push(chunk));
        answer.on("error", failed);
        answer.on("end", () =>
          resolve(
            new Response(Buffer.concat(chunks), {
              status: answer.statusCode ?? 502,
              headers: { "Content-Type": answer.headers["content-type"] ?? "application/json" },
            })
          )
        );
      }
    );
    upstream.on("error", failed);

    if (!request.body) {
      upstream.end();
      return;
    }
    const body = Readable.fromWeb(request.body as ReadableStream<Uint8Array>);
    // An upload that breaks off must not look like a whole one to the API.
    body.on("error", (error) => upstream.destroy(error));
    body.pipe(upstream);
  });
}
