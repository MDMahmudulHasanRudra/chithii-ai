"use client";

import Link from "next/link";
import { useCallback, useEffect, useRef, useState } from "react";
import { API_BASE, api, relativeTime } from "@/lib/api";
import type { ChatMessage, ChatSession, InferenceStatus } from "@/lib/types";
import { Badge, ErrorNote, Icon, Spinner, btn, input } from "@/components/ui";

type StreamEvent =
  | { type: "delta"; text: string }
  | { type: "reasoning"; text: string }
  | {
      type: "done";
      payload: { messageId: string; promptTokens: number; completionTokens: number; durationMs: number };
    }
  | { type: "error"; text: string };

const starters = [
  "Explain what llama.cpp does in one paragraph.",
  "Summarise the key trade-offs of running models locally.",
  "Write a short README intro for a self-hosted AI platform.",
];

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

  useEffect(() => {
    activeRef.current = activeId;
  }, [activeId]);

  const loadMessages = useCallback(async (sessionId: string) => {
    const data = await api<{ session: ChatSession; messages: ChatMessage[] }>(
      `/api/chat/sessions/${sessionId}`
    );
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
  const activeTitle = sessions.find((s) => s.id === activeId)?.title ?? "New chat";

  return (
    <div className="flex h-[calc(100dvh-8.5rem)] min-h-[30rem] flex-col gap-3 md:h-[calc(100dvh-3rem)]">
      {!running && (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-warn/30 bg-warn/[0.08] px-3.5 py-2 text-[12px] text-warn">
          <span className="flex items-center gap-2">
            <Icon name="warning" className="h-3.5 w-3.5" />
            No model is loaded, so messages cannot be answered.
          </span>
          <Link href="/models" className="font-medium underline underline-offset-2">
            Load a model
          </Link>
        </div>
      )}

      <div className="flex min-h-0 flex-1 gap-3">
        <aside className="hidden w-60 shrink-0 flex-col rounded-card border border-line bg-card md:flex">
          <div className="flex items-center justify-between gap-2 border-b border-line px-3 py-2.5">
            <span className="font-mono text-[10px] uppercase tracking-[0.16em] text-muted">
              Chats · {sessions.length}
            </span>
            <button
              className="grid h-6 w-6 place-items-center rounded-md border border-line text-muted transition-colors hover:border-accent/40 hover:text-accent"
              onClick={newSession}
              disabled={streaming}
              title="New chat"
              aria-label="New chat"
            >
              <Icon name="plus" className="h-3.5 w-3.5" />
            </button>
          </div>

          <div className="flex-1 overflow-y-auto p-1.5">
            {sessions.length === 0 ? (
              <p className="px-2 py-4 text-[11.5px] text-muted/70">No conversations yet.</p>
            ) : (
              sessions.map((session) => {
                const active = session.id === activeId;
                return (
                  <div
                    key={session.id}
                    className={`group relative mb-0.5 flex items-center gap-1 rounded-md ${
                      active ? "bg-raised" : "hover:bg-raised/50"
                    }`}
                  >
                    {active && (
                      <span className="absolute inset-y-1.5 left-0 w-[2px] rounded-full bg-accent" />
                    )}
                    <button
                      className="min-w-0 flex-1 px-2.5 py-2 text-left"
                      onClick={() => selectSession(session.id)}
                      title={session.title}
                    >
                      <span
                        className={`block truncate text-[12px] ${
                          active ? "font-medium text-fg" : "text-fg/80"
                        }`}
                      >
                        {session.title}
                      </span>
                      <span className="mt-0.5 block font-mono text-[10px] text-muted/60">
                        {session.messageCount} msgs · {relativeTime(session.updatedAt)}
                      </span>
                    </button>
                    <button
                      className="mr-1 hidden h-5 w-5 shrink-0 place-items-center rounded text-muted/60 hover:text-danger group-hover:grid"
                      onClick={() => deleteSession(session.id)}
                      title="Delete conversation"
                      aria-label={`Delete ${session.title}`}
                    >
                      <Icon name="trash" className="h-3 w-3" />
                    </button>
                  </div>
                );
              })
            )}
          </div>
        </aside>

        <section className="flex min-w-0 flex-1 flex-col overflow-hidden rounded-card border border-line bg-card">
          <header className="flex items-center justify-between gap-3 border-b border-line px-3.5 py-2.5">
            <div className="min-w-0">
              <p className="truncate text-[13px] font-medium text-fg">{activeTitle}</p>
              <p className="truncate font-mono text-[10.5px] text-muted">
                {status?.modelSlug ?? "no model"}
                {useKnowledge && " · knowledge context on"}
              </p>
            </div>
            <div className="flex shrink-0 items-center gap-1.5">
              <button
                onClick={toggleKnowledge}
                aria-pressed={useKnowledge}
                className={`flex items-center gap-1.5 rounded-md border px-2 py-1 text-[11px] transition-colors ${
                  useKnowledge
                    ? "border-accent/40 bg-accent/10 text-accent"
                    : "border-line text-muted hover:border-line-strong hover:text-fg"
                }`}
                title="Attach knowledge base context to this conversation"
              >
                <Icon name="knowledge" className="h-3 w-3" />
                Knowledge {useKnowledge ? "on" : "off"}
              </button>
              <Badge tone={running ? "good" : "warn"} dot>
                {running ? "live" : "offline"}
              </Badge>
            </div>
          </header>

          <div className="flex-1 space-y-4 overflow-y-auto px-3.5 py-4">
            {messages.length === 0 && !streaming && (
              <div className="mx-auto max-w-md pt-6">
                <p className="text-center text-[13px] font-medium text-fg">Start a conversation</p>
                <p className="mt-1 text-center text-[11.5px] text-muted">
                  Tokens stream in as llama.cpp generates them.
                </p>
                <div className="mt-4 space-y-1.5">
                  {starters.map((prompt) => (
                    <button
                      key={prompt}
                      onClick={() => setDraft(prompt)}
                      className="flex w-full items-center justify-between gap-3 rounded-md border border-line bg-base/40 px-3 py-2 text-left text-[12px] text-muted transition-colors hover:border-line-strong hover:text-fg"
                    >
                      <span className="min-w-0 truncate">{prompt}</span>
                      <Icon name="arrow" className="h-3 w-3 shrink-0 opacity-50" />
                    </button>
                  ))}
                </div>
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
                onToggle={() =>
                  setShowReasoning((prev) => ({ ...prev, [message.id]: !prev[message.id] }))
                }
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

          <div className="border-t border-line p-2.5">
            <ErrorNote message={error} />
            <div className="mt-1.5 flex items-end gap-2">
              <textarea
                className={`${input} max-h-40 min-h-[2.6rem] resize-none py-2.5`}
                rows={1}
                placeholder={
                  running
                    ? "Send a message…  (Enter to send, Shift+Enter for newline)"
                    : "Load a model first"
                }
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
              <button
                className={`${btn.primary} h-[2.6rem] shrink-0 px-4`}
                onClick={send}
                disabled={!running || streaming || !draft.trim()}
              >
                {streaming ? <Spinner /> : <Icon name="arrow" className="h-4 w-4" />}
                <span className="sr-only">Send</span>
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
  const [copied, setCopied] = useState(false);

  async function copy() {
    await navigator.clipboard.writeText(content).catch(() => undefined);
    setCopied(true);
    setTimeout(() => setCopied(false), 1200);
  }

  return (
    <div className={`group flex gap-2.5 ${isUser ? "justify-end" : "justify-start"}`}>
      {!isUser && (
        <span className="mt-0.5 grid h-6 w-6 shrink-0 place-items-center rounded-md border border-accent/25 bg-accent/10 font-mono text-[10px] font-semibold text-accent">
          R
        </span>
      )}

      <div className={`min-w-0 max-w-[min(44rem,88%)] ${isUser ? "flex flex-col items-end" : ""}`}>
        {reasoning && reasoning.length > 0 && (
          <div className="mb-1.5">
            <button
              onClick={onToggle}
              className="flex items-center gap-1 rounded border border-line px-1.5 py-0.5 font-mono text-[10px] uppercase tracking-[0.1em] text-muted transition-colors hover:text-fg"
            >
              {open ? "Hide" : "Show"} reasoning
            </button>
            {open && (
              <pre className="mt-1.5 max-h-56 overflow-auto whitespace-pre-wrap rounded-md border border-line bg-shell p-2.5 font-mono text-[11px] leading-relaxed text-muted/85">
                {reasoning}
              </pre>
            )}
          </div>
        )}

        <div
          className={`whitespace-pre-wrap break-words rounded-lg px-3.5 py-2.5 text-[13px] leading-relaxed ${
            isUser
              ? "border border-accent/25 bg-accent/[0.09] text-fg"
              : "border border-line bg-base/45 text-fg/95"
          }`}
        >
          {content}
          {streaming && (
            <span className="ml-0.5 inline-block h-[0.95em] w-[2px] translate-y-[2px] bg-accent align-middle pulse-dot" />
          )}
          {streaming && !content && !reasoning && (
            <span className="text-muted">Thinking…</span>
          )}
        </div>

        <div className="mt-1 flex items-center gap-2 px-0.5">
          {meta && <p className="font-mono text-[10px] text-muted/55">{meta}</p>}
          {!streaming && content.length > 0 && (
            <button
              onClick={copy}
              className="flex items-center gap-1 font-mono text-[10px] text-muted/45 opacity-0 transition-opacity hover:text-fg group-hover:opacity-100"
              aria-label="Copy message"
            >
              <Icon name={copied ? "check" : "copy"} className="h-3 w-3" />
              {copied ? "copied" : "copy"}
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
