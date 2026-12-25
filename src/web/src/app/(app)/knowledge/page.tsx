"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api, formatBytes, formatDate } from "@/lib/api";
import type { KnowledgeDocument } from "@/lib/types";
import {
  Badge,
  Card,
  Empty,
  ErrorNote,
  Field,
  Icon,
  Notice,
  PageHeader,
  Spinner,
  btn,
  input,
  td,
  th,
} from "@/components/ui";

export default function KnowledgePage() {
  const [documents, setDocuments] = useState<KnowledgeDocument[]>([]);
  const [title, setTitle] = useState("");
  const [text, setText] = useState("");
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [dragging, setDragging] = useState(false);
  const fileRef = useRef<HTMLInputElement>(null);

  const load = useCallback(async () => {
    try {
      setDocuments(await api<KnowledgeDocument[]>("/api/knowledge"));
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to load documents");
    }
  }, []);

  useEffect(() => {
    let alive = true;
    api<KnowledgeDocument[]>("/api/knowledge")
      .then((list) => {
        if (!alive) return;
        setDocuments(list);
        setError(null);
      })
      .catch((err) => {
        if (!alive) return;
        setError(err instanceof Error ? err.message : "Failed to load documents");
      });
    return () => {
      alive = false;
    };
  }, []);

  async function addText(event: React.FormEvent) {
    event.preventDefault();
    setBusy("text");
    setError(null);
    setNotice(null);

    try {
      const created = await api<{ chunkCount: number }>("/api/knowledge/text", {
        method: "POST",
        json: { title: title || "Pasted note", content: text },
      });
      setNotice(`Added document — ${created.chunkCount} chunks indexed.`);
      setTitle("");
      setText("");
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to add document");
    } finally {
      setBusy(null);
    }
  }

  async function upload(file: File) {
    setBusy("upload");
    setError(null);
    setNotice(null);

    const form = new FormData();
    form.append("file", file);

    try {
      await api("/api/knowledge/upload", { method: "POST", body: form, headers: {} });
      setNotice(`Uploaded ${file.name}.`);
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Upload failed");
    } finally {
      setBusy(null);
    }
  }

  async function remove(id: string) {
    await api(`/api/knowledge/${id}`, { method: "DELETE" }).catch((err) =>
      setError(err instanceof Error ? err.message : "Delete failed")
    );
    await load();
  }

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="context"
        title="Knowledge"
        description="Reference material retrieved and injected into a chat when the Knowledge toggle is on."
        actions={<Badge>{documents.length} documents</Badge>}
      />

      <div className="flex items-start gap-2 rounded-lg border border-warn/30 bg-warn/[0.07] px-3.5 py-2.5 text-[12px] leading-relaxed text-warn/90">
        <Icon name="warning" className="mt-0.5 h-3.5 w-3.5 shrink-0" />
        <span>
          Retrieval is keyword-based right now — chunks are ranked by term overlap. True vector RAG
          needs an embedding model, which is not installed yet.
        </span>
      </div>

      <ErrorNote message={error} />
      <Notice message={notice} />

      <div className="grid gap-3 lg:grid-cols-2">
        <Card title="Paste text" subtitle="Markdown, plain text or notes">
          <form onSubmit={addText} className="space-y-3">
            <Field label="Title">
              <input
                className={input}
                placeholder="Optional — defaults to “Pasted note”"
                value={title}
                onChange={(e) => setTitle(e.target.value)}
              />
            </Field>
            <Field label="Content">
              <textarea
                className={`${input} h-40 resize-none`}
                placeholder="Paste documentation, a runbook or a knowledge article…"
                value={text}
                onChange={(e) => setText(e.target.value)}
                required
              />
            </Field>
            <div className="flex items-center justify-between gap-3">
              <span className="font-mono text-[10.5px] text-muted/60">
                {text.length.toLocaleString()} chars
              </span>
              <button type="submit" className={btn.primary} disabled={busy !== null || !text.trim()}>
                {busy === "text" ? <Spinner /> : <Icon name="plus" className="h-3.5 w-3.5" />}
                Add document
              </button>
            </div>
          </form>
        </Card>

        <Card title="Upload file" subtitle="Plain text formats · 8 MB limit">
          <div
            role="button"
            tabIndex={0}
            className={`flex h-[15.5rem] cursor-pointer flex-col items-center justify-center gap-2 rounded-lg border border-dashed text-center transition-colors ${
              dragging
                ? "border-accent/60 bg-accent/[0.06]"
                : "border-line hover:border-accent/40 hover:bg-raised/40"
            }`}
            onClick={() => fileRef.current?.click()}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.preventDefault();
                fileRef.current?.click();
              }
            }}
            onDragOver={(e) => {
              e.preventDefault();
              setDragging(true);
            }}
            onDragLeave={() => setDragging(false)}
            onDrop={(e) => {
              e.preventDefault();
              setDragging(false);
              const file = e.dataTransfer.files?.[0];
              if (file) upload(file);
            }}
          >
            {busy === "upload" ? (
              <Spinner className="h-5 w-5 text-accent" />
            ) : (
              <span className="grid h-9 w-9 place-items-center rounded-lg border border-line bg-raised text-muted">
                <Icon name="upload" className="h-4 w-4" />
              </span>
            )}
            <p className="text-[13px] text-fg">Click or drop a file here</p>
            <p className="max-w-[16rem] text-[11.5px] leading-relaxed text-muted/70">
              .txt .md .markdown .json .csv .log — content is chunked and stored in PostgreSQL
            </p>
          </div>
          <input
            ref={fileRef}
            type="file"
            accept=".txt,.md,.markdown,.json,.csv,.log"
            className="hidden"
            onChange={(e) => {
              const file = e.target.files?.[0];
              if (file) upload(file);
              e.target.value = "";
            }}
          />
        </Card>
      </div>

      <Card title="Documents" subtitle="Stored and available for retrieval" bodyClassName="p-0">
        {documents.length === 0 ? (
          <div className="p-4">
            <Empty title="No documents yet" hint="Upload a file or paste text above." />
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[42rem]">
              <thead>
                <tr>
                  <th className={th}>Title</th>
                  <th className={th}>File</th>
                  <th className={th}>Chunks</th>
                  <th className={th}>Size</th>
                  <th className={th}>Added</th>
                  <th className={`${th} text-right`}>Action</th>
                </tr>
              </thead>
              <tbody>
                {documents.map((doc) => (
                  <tr key={doc.id} className="transition-colors hover:bg-raised/30">
                    <td className={`${td} font-medium text-fg`}>{doc.title}</td>
                    <td className={`${td} font-mono text-[11px] text-muted`}>{doc.fileName}</td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>{doc.chunkCount}</td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>
                      {formatBytes(doc.sizeBytes)}
                    </td>
                    <td className={`${td} text-[12px] text-muted`}>{formatDate(doc.createdAt)}</td>
                    <td className={`${td} text-right`}>
                      <button className={btn.danger} onClick={() => remove(doc.id)}>
                        Delete
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </div>
  );
}
