import type { ChatDone } from "@/lib/types";

export type AnswerPart = "text" | "reasoning";

export type AnswerEnd = {
  /** Missing when the stream broke off. An older API leaves out some fields. */
  done: Partial<ChatDone> | null;
  /** Error that the server reported inside the stream. */
  error: string | null;
};

/** Reads the server-sent events of one answer until the stream ends. Rejects when it breaks off. */
export async function readAnswer(
  body: ReadableStream<Uint8Array>,
  onPart: (part: AnswerPart, chunk: string) => void
): Promise<AnswerEnd> {
  const end: AnswerEnd = { done: null, error: null };

  const handle = (raw: string) => {
    const data = raw
      .split(/\r?\n/)
      .filter((line) => line.startsWith("data:"))
      .map((line) => line.slice(5))
      .join("\n");
    if (!data) return;

    let event: { type?: string; text?: string; payload?: Partial<ChatDone> };
    try {
      event = JSON.parse(data);
    } catch {
      return;
    }

    if (event.type === "delta") onPart("text", event.text ?? "");
    else if (event.type === "reasoning") onPart("reasoning", event.text ?? "");
    else if (event.type === "error") end.error = event.text || "The model stopped with an error.";
    else if (event.type === "done") end.done = event.payload ?? {};
  };

  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";

  while (true) {
    const { done, value } = await reader.read();
    if (done) break;

    buffer += decoder.decode(value, { stream: true });
    const events = buffer.split(/\r?\n\r?\n/);
    buffer = events.pop() ?? "";
    events.forEach(handle);
  }

  handle(buffer + decoder.decode());
  return end;
}
