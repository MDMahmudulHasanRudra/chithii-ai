"use client";

import Link from "next/link";
import { useCallback, useEffect, useRef, useState } from "react";
import { API_BASE, api, relativeTime } from "@/lib/api";
import type { ChatMessage, ChatSession, InferenceStatus } from "@/lib/types";
import { Badge, Empty, ErrorNote, Spinner, btn, input } from "@/components/ui";

type StreamEvent =
  | { type: "delta"; text: string }
  | { type: "reasoning"; text: string }
  | { type: "done"; payload: { messageId: string; promptTokens: number; completionTokens: number; durationMs: number } }
  | { type: "error"; text: string };

export default function ChatPage() {
  const [sessions, setSessions] = useState<ChatSession[]>([]);
  const [activeId, setActiveId] = useState<string | null>(null);
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [draft, setDraft] = useState("");
  const [streaming, setStreaming] = useState(false);
  const [streamText, setStreamText] = useState("");
  const [streamReasoning, setStreamReasoning] = useState("");
  const [status, setStatus] = useState<InferenceStatus | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [useKnowledge, setUseKnowledge] = useState(false);
  const [showReasoning, setShowReasoning] = useState<Record<string, boolean>>({});

  const bottomRef = useRef<HTMLDivElement>(null);
  const activeRef = useRef<string | null>(null);

  activeRef.current = activeId;

  const loadMessages = useCallback(async (sessionId: string) => {
    const data = await api<{ session: ChatSession; messages: ChatMessage[] }>(`/api/chat/sessions/${sessionId}`);
    if (activeRef.current !== sessionId) return;
    setMessages(data.messages);
    setUseKnowledge(data.session.useKnowledge);
  }, []);

  const loadSessions = useCallback(async () => {
    const list = await api<ChatSession[]>("/api/chat/sessions");
    setSessions(list);
    return list;
  }, []);

  useEffect(() => {
    let alive = true;

    (async () => {
      try {
        const [list, health] = await Promise.all([
          api<ChatSession[]>("/api/chat/sessions"),
          api<{ status: InferenceStatus }>("/api/models/status"),
        ]);

        if (!alive) return;
        setSessions(list);
        setStatus(health.status);

        if (list.length > 0) {
          setActiveId(list[0].id);
          await loadMessages(list[0].id);
        } else {
          const created = await api<{ id: string }>("/api/chat/sessions", { method: "POST", json: {} });
          if (!alive) return;
          setActiveId(created.id);
          await loadSessions();
        }
      } catch (err) {
        if (alive) setError(err instanceof Error ? err.message : "Failed to load chat");
      }
    })();

    return () => {
      alive = false;
    };
  }, [loadMessages, loadSessions]);

  useEffect(() => {
    bottomRef.current?.scrollIntoView({ behavior: "smooth", block: "end" });
  }, [messages, streamText, streamReasoning]);

  async function selectSession(id: string) {
    if (streaming) return;
    setActiveId(id);
    setMessages([]);
    setError(null);
    await loadMessages(id);
  }

  async function newSession() {
    if (streaming) return;
    const created = await api<{ id: string }>("/api/chat/sessions", { method: "POST", json: {} });
    await loadSessions();
    setActiveId(created.id);
    setMessages([]);
    setUseKnowledge(false);
  }

  async function deleteSession(id: string) {
    if (streaming) return;
    await api(`/api/chat/sessions/${id}`, { method: "DELETE" });
    const list = await loadSessions();
    if (activeId === id) {
      const next = list[0]?.id ?? null;
      setActiveId(next);
      setMessages([]);
      if (next) await loadMessages(next);
    }
  }

  async function toggleKnowledge() {
    if (!activeId) return;
    const next = !useKnowledge;
    setUseKnowledge(next);
    await api(`/api/chat/sessions/${activeId}`, {
      method: "PATCH",
      json: { useKnowledge: next },
    }).catch(() => setUseKnowledge(!next));
  }

  async function send() {
    const content = draft.trim();
    if (!content || streaming || !activeId) return;

    setDraft("");
    setError(null);
    setStreaming(true);
    setStreamText("");
    setStreamReasoning("");
    setMessages((prev) => [
      ...prev,
      {
        id: `local-${Date.now()}`,
        role: "user",
        content,
        reasoningContent: null,
        promptTokens: null,
        completionTokens: null,
        createdAt: new Date().toISOString(),
      },
    ]);

    try {
      const response = await fetch(`${API_BASE}/api/chat/sessions/${activeId}/messages`, {
        method: "POST",
        credentials: "include",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ content }),
      });

      if (!response.ok || !response.body) {
        const body = await response.json().catch(() => null);
        throw new Error(body?.message ?? `Request failed (${response.status})`);
      }

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";
      let streamError: string | null = null;

      const handle = (raw: string) => {
        const line = raw.split("\n").find((l) => l.startsWith("data: "));
        if (!line) return;

        let event: StreamEvent;
        try {
          event = JSON.parse(line.slice(6)) as StreamEvent;
        } catch {
          return;
        }

        if (event.type === "delta") setStreamText((prev) => prev + event.text);
        else if (event.type === "reasoning") setStreamReasoning((prev) => prev + event.text);
        else if (event.type === "error") streamError = event.text;
      };

      while (true) {
        const { done, value } = await reader.read();
        if (done) break;

        buffer += decoder.decode(value, { stream: true });
        const parts = buffer.split("\n\n");
        buffer = parts.pop() ?? "";
        parts.forEach(handle);
      }

      if (buffer.trim()) handle(buffer);
      if (streamError) setError(streamError);

      await loadMessages(activeId);
      await loadSessions();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to send message");
      await loadMessages(activeId).catch(() => undefined);
    } finally {
      setStreaming(false);
      setStreamText("");
      setStreamReasoning("");
    }
  }

  const running = status?.running ?? false;

  return (
    <div className="flex h-[calc(100dvh-6rem)] min-h-[32rem] flex-col gap-4 lg:h-[calc(100dvh-4rem)]">
      {!running && (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-amber-500/25 bg-amber-500/10 px-4 py-2.5 text-xs text-amber-200">
          <span>No model is loaded, so messages cannot be answered.</span>
          <Link href="/models" className="font-medium underline underline-offset-2">
            Load a model
          </Link>
        </div>
      )}

      <div className="flex min-h-0 flex-1 gap-4">
        <aside className="hidden w-56 shrink-0 flex-col rounded-2xl border border-white/[0.07] bg-[#0d0f12] md:flex">
          <div className="flex items-center justify-between border-b border-white/[0.06] px-3 py-2.5">
            <span className="text-xs font-medium text-zinc-400">Chats</span>
            <button className="rounded-md px-1.5 py-1 text-xs text-zinc-400 hover:bg-white/5 hover:text-white" onClick={newSession}>
              + New
            </button>
          </div>

          <div className="flex-1 overflow-y-auto p-2">
            {sessions.length === 0 ? (
              <p className="px-2 py-4 text-xs text-zinc-600">No conversations yet.</p>
            ) : (
              sessions.map((session) => (
                <div
                  key={session.id}
                  className={`group mb-0.5 flex items-center gap-1 rounded-lg px-2 py-2 ${
                    session.id === activeId ? "bg-white/[0.07]" : "hover:bg-white/[0.04]"
                  }`}
                >
                  <button
                    className="min-w-0 flex-1 text-left"
                    onClick={() => selectSession(session.id)}
                    title={session.title}
                  >
                    <span className="block truncate text-xs text-zinc-200">{session.title}</span>
                    <span className="block text-[10px] text-zinc-600">
                      {session.messageCount} msgs · {relativeTime(session.updatedAt)}
                    </span>
                  </button>
                  <button
                    className="hidden shrink-0 rounded px-1 text-xs text-zinc-600 hover:text-red-400 group-hover:block"
                    onClick={() => deleteSession(session.id)}
                    title="Delete"
                  >
                    ×
                  </button>
                </div>
              ))
            )}
          </div>
        </aside>

        <section className="flex min-w-0 flex-1 flex-col rounded-2xl border border-white/[0.07] bg-[#0d0f12]">
          <header className="flex items-center justify-between gap-3 border-b border-white/[0.06] px-4 py-2.5">
            <div className="min-w-0">
              <p className="truncate text-sm text-zinc-200">
                {sessions.find((s) => s.id === activeId)?.title ?? "New chat"}
              </p>
              <p className="text-[11px] text-zinc-600">{status?.modelSlug ?? "no model"}</p>
            </div>
            <div className="flex items-center gap-2">
              <button
                onClick={toggleKnowledge}
                className={`rounded-full border px-2.5 py-1 text-[11px] transition ${
                  useKnowledge
                    ? "border-indigo-400/40 bg-indigo-500/15 text-indigo-200"
                    : "border-white/10 text-zinc-500 hover:text-zinc-300"
                }`}
                title="Attach knowledge base context to this conversation"
              >
                Knowledge {useKnowledge ? "on" : "off"}
              </button>
              <Badge tone={running ? "good" : "warn"}>{running ? "live" : "offline"}</Badge>
            </div>
          </header>

          <div className="flex-1 space-y-4 overflow-y-auto px-4 py-5">
            {messages.length === 0 && !streaming && (
              <div className="mx-auto max-w-md pt-10">
                <Empty title="Start a conversation" hint="The answer streams in as tokens are generated." />
              </div>
            )}

            {messages.map((message) => (
              <MessageBubble
                key={message.id}
                role={message.role}
                content={message.content}
                reasoning={message.reasoningContent}
                meta={
                  message.role === "assistant" && message.completionTokens
                    ? `${message.promptTokens ?? 0} in · ${message.completionTokens} out`
                    : undefined
                }
                open={!!showReasoning[message.id]}
                onToggle={() => setShowReasoning((prev) => ({ ...prev, [message.id]: !prev[message.id] }))}
              />
            ))}

            {streaming && (
              <MessageBubble
                role="assistant"
                content={streamText}
                reasoning={streamReasoning}
                streaming
                open
                onToggle={() => undefined}
              />
            )}

            <div ref={bottomRef} />
          </div>

          <div className="border-t border-white/[0.06] p-3">
            <ErrorNote message={error} />
            <div className="flex items-end gap-2">
              <textarea
                className={`${input} max-h-40 min-h-[2.6rem] resize-none`}
                rows={1}
                placeholder={running ? "Send a message…  (Enter to send, Shift+Enter for newline)" : "Load a model first"}
                value={draft}
                disabled={!running || streaming}
                onChange={(e) => setDraft(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === "Enter" && !e.shiftKey) {
                    e.preventDefault();
                    send();
                  }
                }}
              />
              <button className={btn.primary} onClick={send} disabled={!running || streaming || !draft.trim()}>
                {streaming ? <Spinner /> : "Send"}
              </button>
            </div>
          </div>
        </section>
      </div>
    </div>
  );
}

function MessageBubble({
  role,
  content,
  reasoning,
  meta,
  open,
  onToggle,
  streaming = false,
}: {
  role: string;
  content: string;
  reasoning?: string | null;
  meta?: string;
  open: boolean;
  onToggle: () => void;
  streaming?: boolean;
}) {
  const isUser = role === "user";

  return (
    <div className={`flex gap-3 ${isUser ? "justify-end" : "justify-start"}`}>
      {!isUser && (
        <span className="mt-0.5 grid h-7 w-7 shrink-0 place-items-center rounded-lg bg-gradient-to-br from-indigo-500 to-violet-600 text-[11px] font-bold text-white">
          R
        </span>
      )}

      <div className={`max-w-[min(46rem,85%)] ${isUser ? "items-end" : ""}`}>
        {reasoning && reasoning.length > 0 && (
          <div className="mb-2">
            <button
              onClick={onToggle}
              className="rounded-md border border-white/10 px-2 py-0.5 text-[10px] text-zinc-500 hover:text-zinc-300"
            >
              {open ? "Hide" : "Show"} reasoning
            </button>
            {open && (
              <pre className="mt-1.5 max-h-56 overflow-auto whitespace-pre-wrap rounded-lg border border-white/[0.06] bg-black/40 p-3 font-mono text-[11px] leading-relaxed text-zinc-500">
                {reasoning}
              </pre>
            )}
          </div>
        )}

        <div
          className={`whitespace-pre-wrap break-words rounded-2xl px-4 py-2.5 text-sm leading-relaxed ${
            isUser
              ? "bg-indigo-500/90 text-white"
              : "border border-white/[0.06] bg-white/[0.03] text-zinc-200"
          }`}
        >
          {content}
          {streaming && <span className="ml-0.5 inline-block h-4 w-1.5 animate-pulse bg-indigo-400 align-middle" />}
          {streaming && !content && !reasoning && <span className="text-zinc-500">Thinking…</span>}
        </div>

        {meta && <p className="mt-1 px-1 text-[10px] text-zinc-600">{meta}</p>}
      </div>
    </div>
  );
}
