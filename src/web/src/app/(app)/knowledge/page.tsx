"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api, formatBytes, formatDate } from "@/lib/api";
import type { KnowledgeDocument } from "@/lib/types";
import { Card, Empty, ErrorNote, Spinner, btn, input } from "@/components/ui";

export default function KnowledgePage() {
  const [documents, setDocuments] = useState<KnowledgeDocument[]>([]);
  const [title, setTitle] = useState("");
  const [text, setText] = useState("");
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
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
    load();
  }, [load]);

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
      setNotice(`Added (${created.chunkCount} chunks).`);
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
    <div className="space-y-6">
      <div>
        <h1 className="text-lg font-semibold tracking-tight text-zinc-100">Knowledge</h1>
        <p className="mt-0.5 text-sm text-zinc-500">
          Reference material injected into chats when the Knowledge toggle is on.
        </p>
      </div>

      <div className="rounded-xl border border-amber-500/25 bg-amber-500/[0.07] px-4 py-2.5 text-xs text-amber-200/90">
        Retrieval is keyword-based right now. True vector RAG needs an embedding model, which is not installed yet.
      </div>

      <ErrorNote message={error} />
      {notice && <p className="text-xs text-emerald-300">{notice}</p>}

      <div className="grid gap-4 lg:grid-cols-2">
        <Card title="Paste text" subtitle="Markdown or plain text">
          <form onSubmit={addText} className="space-y-3">
            <input
              className={input}
              placeholder="Title (optional)"
              value={title}
              onChange={(e) => setTitle(e.target.value)}
            />
            <textarea
              className={`${input} h-40 resize-none`}
              placeholder="Paste documentation, notes or a knowledge article…"
              value={text}
              onChange={(e) => setText(e.target.value)}
              required
            />
            <button type="submit" className={btn.primary} disabled={busy !== null || !text.trim()}>
              {busy === "text" ? <Spinner /> : null} Add document
            </button>
          </form>
        </Card>

        <Card title="Upload file" subtitle=".txt, .md and other plain-text formats (max 8 MB)">
          <div
            className="flex h-40 cursor-pointer flex-col items-center justify-center gap-2 rounded-xl border border-dashed border-white/10 text-center transition hover:border-indigo-400/40 hover:bg-white/[0.02]"
            onClick={() => fileRef.current?.click()}
            onDragOver={(e) => e.preventDefault()}
            onDrop={(e) => {
              e.preventDefault();
              const file = e.dataTransfer.files?.[0];
              if (file) upload(file);
            }}
          >
            {busy === "upload" ? <Spinner className="h-5 w-5 text-zinc-400" /> : null}
            <p className="text-sm text-zinc-400">Click or drop a file here</p>
            <p className="text-xs text-zinc-600">Content is chunked and stored in PostgreSQL</p>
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

      <Card title="Documents" subtitle={`${documents.length} stored`} bodyClassName="p-0">
        {documents.length === 0 ? (
          <div className="p-5">
            <Empty title="No documents yet" hint="Upload a file or paste text above." />
          </div>
        ) : (
          <table className="w-full text-sm">
            <thead>
              <tr className="border-b border-white/[0.06] text-left text-[11px] uppercase tracking-wider text-zinc-500">
                <th className="px-5 py-2.5 font-medium">Title</th>
                <th className="px-3 py-2.5 font-medium">File</th>
                <th className="px-3 py-2.5 font-medium">Chunks</th>
                <th className="px-3 py-2.5 font-medium">Size</th>
                <th className="px-3 py-2.5 font-medium">Added</th>
                <th className="px-5 py-2.5 text-right font-medium">Action</th>
              </tr>
            </thead>
            <tbody>
              {documents.map((doc) => (
                <tr key={doc.id} className="border-b border-white/[0.03] last:border-0">
                  <td className="px-5 py-3 text-zinc-200">{doc.title}</td>
                  <td className="px-3 py-3 font-mono text-xs text-zinc-500">{doc.fileName}</td>
                  <td className="px-3 py-3 text-zinc-400">{doc.chunkCount}</td>
                  <td className="px-3 py-3 text-zinc-400">{formatBytes(doc.sizeBytes)}</td>
                  <td className="px-3 py-3 text-zinc-500">{formatDate(doc.createdAt)}</td>
                  <td className="px-5 py-3 text-right">
                    <button className={btn.danger} onClick={() => remove(doc.id)}>
                      Delete
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </div>
  );
}
