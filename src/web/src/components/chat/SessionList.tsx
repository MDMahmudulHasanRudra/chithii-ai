"use client";

import { memo, useRef, useState, type ReactNode } from "react";
import { relativeTime } from "@/lib/api";
import type { ChatSession } from "@/lib/types";
import { Icon, btn } from "@/components/ui";
import { guessLang } from "./text";

export const iconButton =
  "grid h-7 w-7 shrink-0 place-items-center rounded-md border border-line text-muted transition-colors hover:border-line-strong hover:text-fg pointer-coarse:h-10 pointer-coarse:w-10";

/** The conversation list, used in the side column and in the drawer on phones. */
export const SessionList = memo(function SessionList({
  sessions,
  error,
  activeId,
  answeringId,
  onOpen,
  onNew,
  onDelete,
  onRetry,
  close,
}: {
  /** Null until the first load has finished. */
  sessions: ChatSession[] | null;
  error: string | null;
  activeId: string | null;
  /** The conversation that is being answered right now. */
  answeringId: string | null;
  onOpen: (id: string) => void;
  onNew: () => void;
  onDelete: (id: string) => void;
  onRetry: () => void;
  close?: ReactNode;
}) {
  const [confirming, setConfirming] = useState<string | null>(null);
  // Where the keyboard focus goes back to after "Keep".
  const [kept, setKept] = useState<string | null>(null);
  const newRef = useRef<HTMLButtonElement>(null);

  return (
    <div className="flex h-full min-h-0 flex-col">
      <div className="flex items-center justify-between gap-2 border-b border-line px-3 py-2">
        <h2 className="text-[12.5px] font-medium text-fg">
          Chats{sessions && sessions.length > 0 && (
            <span className="ml-1.5 font-mono text-[11px] font-normal tabular-nums text-muted">
              {sessions.length}
            </span>
          )}
        </h2>
        <div className="flex items-center gap-1.5">
          <button
            ref={newRef}
            type="button"
            className={iconButton}
            onClick={onNew}
            title="New chat"
            aria-label="New chat"
          >
            <Icon name="plus" className="h-3.5 w-3.5" />
          </button>
          {close}
        </div>
      </div>

      <div className="flex-1 overflow-y-auto overscroll-contain p-1.5">
        {error && (
          <div className="px-2 py-3 text-[12px] text-muted">
            <p role="alert">Could not load your chats. {error}</p>
            <button type="button" className={`${btn.ghost} mt-2.5 w-full`} onClick={onRetry}>
              Try again
            </button>
          </div>
        )}
        {!error && sessions === null && <p className="px-2 py-4 text-[12px] text-muted">Loading…</p>}
        {!error && sessions?.length === 0 && (
          <p className="px-2 py-4 text-[12px] text-muted">No chats yet. Your first message starts one.</p>
        )}

        <ul>
          {sessions?.map((session) =>
            confirming === session.id ? (
              <ConfirmRow
                key={session.id}
                title={session.title}
                onKeep={() => {
                  setKept(session.id);
                  setConfirming(null);
                }}
                onDelete={() => {
                  newRef.current?.focus();
                  setConfirming(null);
                  onDelete(session.id);
                }}
              />
            ) : (
              <SessionRow
                key={session.id}
                session={session}
                active={session.id === activeId}
                answering={session.id === answeringId}
                onOpen={() => onOpen(session.id)}
                focusDelete={session.id === kept}
                onAskDelete={() => setConfirming(session.id)}
              />
            )
          )}
        </ul>
      </div>
    </div>
  );
});

function SessionRow({
  session,
  active,
  answering,
  focusDelete,
  onOpen,
  onAskDelete,
}: {
  session: ChatSession;
  active: boolean;
  answering: boolean;
  focusDelete: boolean;
  onOpen: () => void;
  onAskDelete: () => void;
}) {
  return (
    <li
      className={`group relative mb-0.5 flex items-center gap-1 rounded-md transition-colors ${
        active ? "bg-raised" : "hover:bg-raised/50"
      }`}
    >
      {active && <span className="absolute inset-y-1.5 left-0 w-[2px] rounded-full bg-accent" />}
      <button
        type="button"
        className="min-w-0 flex-1 rounded-md px-2.5 py-2 text-left"
        onClick={onOpen}
        aria-current={active ? "true" : undefined}
        title={session.title}
      >
        <span
          dir="auto"
          lang={guessLang(session.title)}
          className={`block truncate text-[12.5px] text-fg ${active ? "font-medium" : ""}`}
        >
          {session.title}
        </span>
        <span className="mt-0.5 flex items-center gap-1.5 text-[11px] text-muted">
          {answering ? (
            <>
              <span className="h-1.5 w-1.5 rounded-full bg-accent pulse-dot" aria-hidden="true" />
              Answering…
            </>
          ) : (
            `${session.messageCount} ${session.messageCount === 1 ? "message" : "messages"} · ${relativeTime(session.updatedAt)}`
          )}
        </span>
      </button>
      {!answering && (
        <button
          type="button"
          className="mr-1 grid h-7 w-7 shrink-0 place-items-center rounded text-muted transition-[color,opacity] hover:text-danger can-hover:opacity-0 group-hover:opacity-100 focus-visible:opacity-100 pointer-coarse:h-10 pointer-coarse:w-10"
          onClick={onAskDelete}
          autoFocus={focusDelete}
          title="Delete chat"
          aria-label={`Delete ${session.title}`}
        >
          <Icon name="trash" className="h-3.5 w-3.5" />
        </button>
      )}
    </li>
  );
}

function ConfirmRow({
  title,
  onKeep,
  onDelete,
}: {
  title: string;
  onKeep: () => void;
  onDelete: () => void;
}) {
  return (
    <li
      role="group"
      aria-label={`Delete ${title}?`}
      className="mb-0.5 flex min-h-[3.1rem] items-center gap-1.5 rounded-md bg-raised px-2.5 py-1.5"
      onKeyDown={(event) => {
        if (event.key !== "Escape") return;
        // Only leave the question; do not close the drawer as well.
        event.preventDefault();
        event.stopPropagation();
        onKeep();
      }}
    >
      <span className="min-w-0 flex-1 text-[12.5px] text-fg">Delete chat?</span>
      <button type="button" className={btn.danger} onClick={onDelete}>
        Delete
      </button>
      {/* Sits where the delete button was, so a double click does not delete. */}
      <button type="button" className={btn.subtle} onClick={onKeep} autoFocus>
        Keep
      </button>
    </li>
  );
}
