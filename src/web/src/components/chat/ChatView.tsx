"use client";

import Link from "next/link";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { ApiError, api, apiFetch, errorText } from "@/lib/api";
import type { ChatDone, ChatMessage, ChatSession } from "@/lib/types";
import { useInferenceStatus } from "@/components/Shell";
import { Badge, ErrorNote, Icon } from "@/components/ui";
import { Composer } from "./Composer";
import { MessageBubble } from "./MessageBubble";
import { SessionDrawer } from "./SessionDrawer";
import { SessionList, iconButton } from "./SessionList";
import { readAnswer, type AnswerEnd } from "./stream";
import { guessLang } from "./text";
import { useStickToBottom } from "./useStickToBottom";

/** What is on screen. A new chat has no session until its first message is sent. */
type View = { key: string; sessionId: string | null };

/** The answer that is being written. One at a time; the user can look at other chats meanwhile. */
type Run = {
  controller: AbortController;
  viewKey: string;
  sessionId: string | null;
  content: string;
  /** All messages of the conversation, including the one just sent. */
  messages: ChatMessage[];
  text: string;
  reasoning: string;
  frame: number;
  /** The message is on its way, so the server may have saved it. */
  sent: boolean;
  /** The server accepted the message and began to answer. */
  started: boolean;
};

/** The part of a run that is drawn, updated at most once per frame. */
type Live = Pick<Run, "viewKey" | "sessionId" | "text" | "reasoning">;

const starters = [
  "Explain what llama.cpp does in one paragraph.",
  "Summarise the key trade-offs of running models locally.",
  "Write a short README intro for a self-hosted AI platform.",
];

const CONTINUE = "Continue exactly where you stopped.";

let localId = 0;

function localMessage(role: ChatMessage["role"], content: string): ChatMessage {
  return {
    id: `local-${++localId}`,
    role,
    content,
    reasoningContent: null,
    promptTokens: null,
    completionTokens: null,
    createdAt: new Date().toISOString(),
  };
}

const userMessages = (list: ChatMessage[]) => list.filter((message) => message.role === "user").length;
const pause = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

export default function ChatView() {
  const { status, ready, refresh: refreshStatus } = useInferenceStatus();

  const [sessions, setSessions] = useState<ChatSession[] | null>(null);
  const [listError, setListError] = useState<string | null>(null);
  const [view, setView] = useState<View>({ key: "start", sessionId: null });
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [loading, setLoading] = useState(true);
  const [live, setLive] = useState<Live | null>(null);
  const [answers, setAnswers] = useState<Record<string, Partial<ChatDone>>>({});
  const [draft, setDraft] = useState("");
  const [useKnowledge, setUseKnowledge] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [announcement, setAnnouncement] = useState("");

  const viewRef = useRef(view);
  const runRef = useRef<Run | null>(null);
  /** The knowledge switch of the chat in runRef, which can be changed while the answer comes in. */
  const runKnowledge = useRef(false);
  const lastRunRef = useRef<Run | null>(null);
  const loadRef = useRef<AbortController | null>(null);
  const leftRef = useRef(false);
  const fieldRef = useRef<HTMLTextAreaElement>(null);
  const { boxRef, away, onScroll, follow, pin, jump } = useStickToBottom();

  /** Changes the view now, so that answers to older requests can see that they are too late. */
  const show = useCallback((next: View) => {
    viewRef.current = next;
    setView(next);
  }, []);

  const focusField = useCallback(() => {
    // On a phone this would open the keyboard over the answer.
    if (!window.matchMedia("(pointer: coarse)").matches) fieldRef.current?.focus();
  }, []);

  const loadSessions = useCallback(async () => {
    try {
      const list = await api<ChatSession[]>("/api/chat/sessions");
      if (!leftRef.current) {
        setSessions(list);
        setListError(null);
      }
      return list;
    } catch (err) {
      if (!leftRef.current) setListError(errorText(err));
      return null;
    }
  }, []);

  const startNew = useCallback(() => {
    loadRef.current?.abort();
    show({ key: `new-${++localId}`, sessionId: null });
    setMessages([]);
    setLoading(false);
    setUseKnowledge(false);
    setError(null);
    pin();
  }, [show, pin]);

  const openSession = useCallback(
    async (id: string) => {
      loadRef.current?.abort();
      show({ key: id, sessionId: id });
      setError(null);
      pin();

      // Still being answered: the run knows more than the server.
      if (runRef.current?.sessionId === id) {
        setMessages(runRef.current.messages);
        setUseKnowledge(runKnowledge.current);
        setLoading(false);
        return;
      }

      const controller = new AbortController();
      loadRef.current = controller;
      setMessages([]);
      setLoading(true);

      try {
        const data = await api<{ session: ChatSession; messages: ChatMessage[] }>(
          `/api/chat/sessions/${id}`,
          { signal: controller.signal }
        );
        if (controller.signal.aborted) return;
        setMessages(data.messages);
        setUseKnowledge(data.session.useKnowledge);
        setLoading(false);
      } catch (err) {
        if (controller.signal.aborted) return;
        if (err instanceof ApiError && err.status === 404) {
          startNew();
          void loadSessions();
          setError("This chat no longer exists. It may have been deleted in another window.");
        } else {
          setLoading(false);
          setError(`Could not open this chat. ${errorText(err)}`);
        }
      }
    },
    [show, pin, startNew, loadSessions]
  );

  const loadStart = useCallback(async () => {
    const list = await loadSessions();
    // Do not take the page away from someone who already started something.
    if (leftRef.current || viewRef.current.key !== "start") return;
    if (list?.[0]) await openSession(list[0].id);
    else startNew();
  }, [loadSessions, openSession, startNew]);

  useEffect(() => {
    leftRef.current = false;
    // The state changes happen after the first await.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadStart();

    return () => {
      // The server keeps the part of the answer that was written so far.
      leftRef.current = true;
      runRef.current?.controller.abort();
      loadRef.current?.abort();
    };
  }, [loadStart]);

  const shown =
    live !== null &&
    (live.viewKey === view.key || (live.sessionId !== null && live.sessionId === view.sessionId));

  useLayoutEffect(follow, [follow, messages, live, view.key]);

  const stop = useCallback(() => {
    runRef.current?.controller.abort();
    focusField();
  }, [focusField]);

  async function send(override?: string) {
    const content = (override ?? draft).trim();
    if (!content || runRef.current || loading || !canSend) return;

    const { key: viewKey, sessionId } = viewRef.current;
    const run: Run = {
      controller: new AbortController(),
      viewKey,
      sessionId,
      content,
      messages: [...messages, localMessage("user", content)],
      text: "",
      reasoning: "",
      frame: 0,
      sent: false,
      started: false,
    };
    const { signal } = run.controller;
    const draw = () => {
      run.frame = 0;
      setLive({ viewKey, sessionId: run.sessionId, text: run.text, reasoning: run.reasoning });
    };

    runRef.current = run;
    runKnowledge.current = useKnowledge;
    lastRunRef.current = run;
    if (override === undefined) setDraft("");
    setError(null);
    setMessages(run.messages);
    setAnnouncement("Writing an answer.");
    draw();
    pin();
    focusField();

    let end: AnswerEnd | null = null;
    let failure: unknown = null;

    try {
      if (run.sessionId === null) {
        const created = await api<{ id: string }>("/api/chat/sessions", { method: "POST", json: {} });
        run.sessionId = created.id;
        // If this message fails, the next one uses the same session.
        if (viewRef.current.key === viewKey) show({ key: viewKey, sessionId: created.id });
        signal.throwIfAborted();
        draw();
        if (useKnowledge) {
          await api(`/api/chat/sessions/${created.id}`, {
            method: "PATCH",
            json: { useKnowledge: true },
            signal,
          });
        }
      }

      run.sent = true;
      const response = await apiFetch(`/api/chat/sessions/${run.sessionId}/messages`, {
        method: "POST",
        json: { content },
        signal,
      });
      run.started = true;
      // The first message gives the chat its title.
      if (sessionId === null) void loadSessions();
      if (!response.body) throw new Error("No answer body");

      end = await readAnswer(response.body, (part, chunk) => {
        run[part] += chunk;
        // Tokens can arrive faster than the screen refreshes.
        if (!run.frame) run.frame = requestAnimationFrame(draw);
      });
    } catch (err) {
      failure = err;
    }

    cancelAnimationFrame(run.frame);
    if (leftRef.current) return;
    runRef.current = null;
    await finish(run, end, failure);
  }

  /** Moves the answer from the stream into the message list, then sorts out what went wrong. */
  async function finish(run: Run, end: AnswerEnd | null, failure: unknown) {
    const inView = () =>
      viewRef.current.key === run.viewKey ||
      (run.sessionId !== null && viewRef.current.sessionId === run.sessionId);
    const done = end?.done;
    const answer: ChatMessage | null =
      run.text || run.reasoning
        ? {
            ...localMessage("assistant", run.text),
            reasoningContent: run.reasoning || null,
            promptTokens: done?.promptTokens ?? null,
            completionTokens: done?.completionTokens ?? null,
          }
        : null;
    if (answer && done?.messageId) answer.id = done.messageId;

    // In one update, so the answer never leaves the screen.
    setLive(null);
    if (inView()) setMessages(answer ? [...run.messages, answer] : run.messages);

    if (done && !end?.error) {
      if (answer) setAnswers((prev) => ({ ...prev, [answer.id]: done }));
      else if (inView()) setError("The model gave an empty answer. Try asking in another way.");
      setAnnouncement("Answer finished.");
      void loadSessions();
      return;
    }

    const stopped = run.controller.signal.aborted;
    // The API checks everything before it saves, so a 4xx means that nothing was saved.
    const refused = failure instanceof ApiError && failure.status >= 400 && failure.status < 500;
    const gone = refused && (failure as ApiError).status === 404;

    if (stopped) setAnnouncement("Answer stopped.");
    else {
      setAnnouncement("");
      const reason =
        end?.error ??
        (run.started ? "The connection was lost before the answer was finished." : errorText(failure));
      const text = gone ? "This chat no longer exists. Send your message again to start a new one." : reason;
      if (inView() || !run.started) setError(text);
      refreshStatus();
    }

    const giveBack = () =>
      setDraft((current) => (current.trim() ? `${run.content}\n\n${current}` : run.content));

    if (refused || !run.sent) {
      if (inView()) {
        if (gone) show({ key: `new-${++localId}`, sessionId: null });
        setMessages(gone ? [] : run.messages.slice(0, -1));
      }
      // "Continue" was not typed by the user.
      if (run.content !== CONTINUE) giveBack();
      void loadSessions();
      return;
    }

    // Load what the server kept. After a stop it needs a moment to notice and save.
    const expected = run.messages.length + (answer ? 1 : 0);
    let saved: ChatMessage[] | null = null;
    for (const wait of [120, 400, 1200]) {
      await pause(wait);
      if (leftRef.current) return;
      const data = await api<{ messages: ChatMessage[] }>(`/api/chat/sessions/${run.sessionId}`).catch(
        () => null
      );
      if (leftRef.current) return;
      if (data) saved = data.messages;
      if ((saved && saved.length >= expected) || (!data && !run.started)) break;
    }

    const kept = saved ? userMessages(saved) >= userMessages(run.messages) : run.started;
    // Not when the user has sent something new in the meantime.
    if (inView() && lastRunRef.current === run) {
      if (saved && saved.length >= expected) setMessages(saved);
      else if (!kept) setMessages(run.messages.slice(0, -1));
    }
    if (!kept && run.content !== CONTINUE) giveBack();
    void loadSessions();
  }

  const deleteSession = useCallback(
    async (id: string) => {
      try {
        await api(`/api/chat/sessions/${id}`, { method: "DELETE" });
      } catch (err) {
        // Already deleted somewhere else is fine.
        if (!(err instanceof ApiError && err.status === 404)) {
          if (!leftRef.current) setError(`Could not delete the chat. ${errorText(err)}`);
          return;
        }
      }
      if (leftRef.current) return;

      setSessions((prev) => prev?.filter((session) => session.id !== id) ?? null);
      const list = await loadSessions();
      if (leftRef.current || viewRef.current.sessionId !== id) return;
      if (list?.[0]) await openSession(list[0].id);
      else startNew();
    },
    [loadSessions, openSession, startNew]
  );

  async function toggleKnowledge() {
    const next = !useKnowledge;
    const { sessionId } = viewRef.current;
    setUseKnowledge(next);
    // A new chat has nothing to save yet: the first message takes the setting along.
    if (!sessionId) return;

    const running = runRef.current?.sessionId === sessionId;
    if (running) runKnowledge.current = next;

    try {
      await api(`/api/chat/sessions/${sessionId}`, { method: "PATCH", json: { useKnowledge: next } });
    } catch (err) {
      if (running) runKnowledge.current = !next;
      if (leftRef.current || viewRef.current.sessionId !== sessionId) return;
      setUseKnowledge(!next);
      setError(`Could not change the knowledge setting. ${errorText(err)}`);
    }
  }

  const continueAnswer = () => void send(CONTINUE);

  const closeDrawer = useCallback(() => setDrawerOpen(false), []);

  const pickSession = useCallback(
    (id: string) => {
      setDrawerOpen(false);
      if (viewRef.current.sessionId !== id || error) void openSession(id);
    },
    [openSession, error]
  );

  const untouched = !loading && !error && messages.length === 0;
  const pickNew = useCallback(() => {
    setDrawerOpen(false);
    if (!untouched) startNew();
    focusField();
  }, [untouched, startNew, focusField]);

  // While the weights load, the API holds a message back until the model is ready.
  const canSend = status === null || status.running;
  const loadingModel = status !== null && status.running && !ready;
  const waiting = loadingModel ? "Waiting for the model to load…" : "Thinking…";
  const title = sessions?.find((session) => session.id === view.sessionId)?.title ?? "New chat";
  const listProps = {
    sessions,
    error: listError,
    activeId: view.sessionId,
    answeringId: live?.sessionId ?? null,
    onOpen: pickSession,
    onNew: pickNew,
    onDelete: deleteSession,
    onRetry: loadStart,
  };

  return (
    <div className="-mx-2 -my-3 flex h-[calc(100dvh-7rem)] min-h-[18rem] flex-col gap-3 md:m-0 md:h-[calc(100dvh-3rem)] md:min-h-[30rem]">
      <p className="sr-only" role="status">
        {announcement}
      </p>

      {status !== null && !ready && (
        <div
          role="status"
          className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 rounded-lg border border-warn/30 bg-warn/[0.08] px-3.5 py-2 text-[12.5px] text-warn"
        >
          {loadingModel ? (
            <span className="flex min-w-0 items-center gap-2">
              <span className="h-1.5 w-1.5 shrink-0 rounded-full bg-warn pulse-dot" aria-hidden="true" />
              <span className="min-w-0 break-words">
                Loading model{status.modelSlug ? ` ${status.modelSlug}` : ""}… You can already write.
              </span>
            </span>
          ) : (
            <>
              <span className="flex min-w-0 flex-1 items-start gap-2">
                <Icon name="warning" className="mt-0.5 h-3.5 w-3.5 shrink-0" />
                <span className="line-clamp-3 min-w-0 [overflow-wrap:anywhere]" title={status.lastError ?? undefined}>
                  {status.lastError
                    ? `The model could not be loaded: ${status.lastError}`
                    : "No model is loaded, so messages cannot be answered."}
                </span>
              </span>
              <Link
                href="/models"
                className="inline-flex shrink-0 items-center font-medium underline underline-offset-2 pointer-coarse:min-h-10"
              >
                {status.lastError ? "Open Models" : "Load a model"}
              </Link>
            </>
          )}
        </div>
      )}

      <div className="flex min-h-0 flex-1 gap-3">
        <aside
          aria-label="Chats"
          className="hidden w-60 shrink-0 overflow-hidden rounded-card border border-line bg-card md:block"
        >
          <SessionList {...listProps} />
        </aside>

        <SessionDrawer open={drawerOpen} onClose={closeDrawer}>
          <SessionList
            {...listProps}
            close={
              <button type="button" className={iconButton} onClick={closeDrawer} aria-label="Close chats">
                <Icon name="close" className="h-3.5 w-3.5" />
              </button>
            }
          />
        </SessionDrawer>

        <section
          aria-label="Conversation"
          className="relative flex min-w-0 flex-1 flex-col overflow-hidden rounded-card border border-line bg-card"
        >
          <header className="flex items-center justify-between gap-2 border-b border-line px-2.5 py-2 md:px-3.5">
            <button
              type="button"
              className={`${iconButton} md:hidden`}
              onClick={() => setDrawerOpen(true)}
              aria-label="Show chats"
              aria-haspopup="dialog"
            >
              <Icon name="menu" className="h-4 w-4" />
            </button>
            <div className="min-w-0 flex-1">
              <h1
                dir="auto"
                lang={guessLang(title)}
                className="truncate text-[13px] font-medium text-fg"
              >
                {title}
              </h1>
              <p className="truncate font-mono text-[11px] text-muted">
                {status ? (status.modelSlug ?? "no model") : "\u00a0"}
              </p>
            </div>
            <div className="flex shrink-0 items-center gap-1.5">
              <button
                type="button"
                className={`${iconButton} md:hidden`}
                onClick={pickNew}
                aria-label="New chat"
              >
                <Icon name="plus" className="h-4 w-4" />
              </button>
              <button
                type="button"
                onClick={toggleKnowledge}
                className={`flex items-center gap-1.5 rounded-md border px-2 py-1 text-[11.5px] transition-colors pointer-coarse:min-h-10 ${
                  useKnowledge
                    ? "border-accent/40 bg-accent/10 text-accent"
                    : "border-line text-muted hover:border-line-strong hover:text-fg"
                }`}
                title="Use your documents from Knowledge in this chat"
              >
                <Icon name="knowledge" className="h-3.5 w-3.5" />
                <span>
                  <span className="sr-only sm:not-sr-only">Knowledge </span>
                  {useKnowledge ? "on" : "off"}
                </span>
              </button>
              {status && (
                <span className="hidden sm:inline-flex">
                  <Badge tone={ready ? "good" : "warn"} dot>
                    {ready ? "live" : loadingModel ? "loading" : "offline"}
                  </Badge>
                </span>
              )}
            </div>
          </header>

          <div className="relative min-h-0 flex-1">
            <div
              ref={boxRef}
              onScroll={onScroll}
              className="h-full space-y-4 overflow-y-auto overscroll-contain px-3.5 py-4"
            >
              {loading && (
                <p role="status" className="pt-6 text-center text-[12.5px] text-muted">
                  Loading…
                </p>
              )}

              {untouched && !shown && (
                <div className="mx-auto max-w-md pt-6">
                  <h2 className="text-center text-[14px] font-medium text-fg">Start a conversation</h2>
                  <p className="mt-1 text-center text-[12.5px] text-muted">
                    Answers come from the model running on your own server.
                  </p>
                  <div className="mt-4 space-y-1.5">
                    {starters.map((prompt) => (
                      <button
                        key={prompt}
                        type="button"
                        onClick={() => {
                          setDraft(prompt);
                          fieldRef.current?.focus();
                        }}
                        className="flex w-full items-center justify-between gap-3 rounded-md border border-line bg-base/40 px-3 py-2 text-left text-[12.5px] text-muted transition-colors hover:border-line-strong hover:text-fg pointer-coarse:min-h-10"
                      >
                        <span className="min-w-0">{prompt}</span>
                        <Icon name="arrow" className="h-3 w-3 shrink-0" />
                      </button>
                    ))}
                  </div>
                </div>
              )}

              {/* Messages are only ever added at the end, so the position is a stable key: the
                  streamed answer stays the same element when it becomes a saved message. */}
              <div key={view.key} className="space-y-4">
                {(shown ? [...messages, null] : messages).map((message, index) =>
                  message === null ? (
                    <MessageBubble
                      key={index}
                      role="assistant"
                      content={live?.text ?? ""}
                      reasoning={live?.reasoning || null}
                      waiting={waiting}
                    />
                  ) : (
                    <MessageBubble
                      key={index}
                      role={message.role}
                      content={message.content}
                      reasoning={message.reasoningContent}
                      promptTokens={message.promptTokens}
                      completionTokens={message.completionTokens}
                      info={answers[message.id]}
                      onContinue={
                        index === messages.length - 1 &&
                        !live &&
                        canSend &&
                        answers[message.id]?.finishReason === "length"
                          ? continueAnswer
                          : undefined
                      }
                    />
                  )
                )}
              </div>
            </div>

            {away && (
              <button
                type="button"
                onClick={jump}
                className="absolute bottom-3 left-1/2 inline-flex -translate-x-1/2 items-center gap-1.5 rounded-full border border-line-strong bg-raised px-3 py-1.5 text-[12px] font-medium text-fg shadow-[0_6px_18px_-6px_rgb(0_0_0/0.6)] transition-colors hover:border-muted pointer-coarse:min-h-10"
              >
                <Icon name="down" className="h-3.5 w-3.5" />
                Jump to latest
              </button>
            )}
          </div>

          <div className="space-y-2 border-t border-line p-2.5">
            <ErrorNote message={error} />
            <Composer
              fieldRef={fieldRef}
              draft={draft}
              onDraft={setDraft}
              onSend={() => void send()}
              onStop={stop}
              streaming={live !== null}
              canSend={canSend && !loading}
              placeholder={canSend ? "Send a message…" : "Write a message. Load a model to send it."}
            />
          </div>
        </section>
      </div>
    </div>
  );
}
