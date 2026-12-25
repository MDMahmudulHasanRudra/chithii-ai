// A rewrite passes on only `proxyClientMaxBodySize` of a body and keeps it in memory. This route
// wins over the rewrite and streams the model file to the API instead.
const backend = process.env.BACKEND_INTERNAL_URL ?? "http://localhost:5080";

export async function POST(request: Request) {
  const headers = new Headers();
  for (const name of ["content-type", "cookie", "authorization"]) {
    const value = request.headers.get(name);
    if (value) headers.set(name, value);
  }

  try {
    const answer = await fetch(`${backend}/api/models/import`, {
      method: "POST",
      headers,
      body: request.body,
      signal: request.signal,
      duplex: "half",
    } as RequestInit);
    return new Response(answer.body, {
      status: answer.status,
      headers: { "Content-Type": answer.headers.get("content-type") ?? "application/json" },
    });
  } catch {
    return Response.json({ message: "The upload to the API failed. Try again." }, { status: 502 });
  }
}
