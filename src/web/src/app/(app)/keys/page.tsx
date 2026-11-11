"use client";

import { useCallback, useEffect, useState } from "react";
import { api, formatDate, relativeTime } from "@/lib/api";
import type { ApiKey } from "@/lib/types";
import { Badge, Card, Empty, ErrorNote, Spinner, btn, input } from "@/components/ui";

export default function ApiKeysPage() {
  const [keys, setKeys] = useState<ApiKey[]>([]);
  const [name, setName] = useState("");
  const [limit, setLimit] = useState("");
  const [plaintext, setPlaintext] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);

  const load = useCallback(async () => {
    try {
      setKeys(await api<ApiKey[]>("/api/apikeys"));
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to load keys");
    }
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  async function create(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);

    try {
      const created = await api<{ plaintext: string }>("/api/apikeys", {
        method: "POST",
        json: { name, rateLimitPerMinute: limit ? Number(limit) : null },
      });
      setPlaintext(created.plaintext);
      setName("");
      setLimit("");
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to create key");
    } finally {
      setBusy(false);
    }
  }

  async function revoke(id: string) {
    await api(`/api/apikeys/${id}`, { method: "DELETE" }).catch((err) =>
      setError(err instanceof Error ? err.message : "Failed to revoke")
    );
    await load();
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-lg font-semibold tracking-tight text-zinc-100">API Keys</h1>
        <p className="mt-0.5 text-sm text-zinc-500">
          Keys authenticate the OpenAI-compatible <code className="font-mono text-xs text-zinc-400">/v1</code> endpoints.
        </p>
      </div>

      <ErrorNote message={error} />

      {plaintext && (
        <div className="rounded-2xl border border-emerald-500/30 bg-emerald-500/[0.07] p-5">
          <p className="text-xs font-medium text-emerald-300">Copy this key now — it is shown only once.</p>
          <div className="mt-2 flex flex-wrap items-center gap-2">
            <code className="min-w-0 flex-1 break-all rounded-lg border border-white/10 bg-black/50 px-3 py-2 font-mono text-xs text-emerald-200">
              {plaintext}
            </code>
            <button
              className={btn.ghost}
              onClick={async () => {
                await navigator.clipboard.writeText(plaintext);
                setCopied(true);
                setTimeout(() => setCopied(false), 1500);
              }}
            >
              {copied ? "Copied" : "Copy"}
            </button>
            <button className={btn.ghost} onClick={() => setPlaintext(null)}>
              Done
            </button>
          </div>
        </div>
      )}

      <Card title="Create key" subtitle="Rate limit is optional (requests per minute)">
        <form onSubmit={create} className="flex flex-wrap items-end gap-3">
          <label className="min-w-[12rem] flex-1">
            <span className="mb-1.5 block text-xs text-zinc-400">Name</span>
            <input
              className={input}
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder="Production bot"
              required
            />
          </label>
          <label className="w-32">
            <span className="mb-1.5 block text-xs text-zinc-400">Rate limit</span>
            <input
              className={input}
              value={limit}
              onChange={(e) => setLimit(e.target.value.replace(/\D/g, ""))}
              placeholder="none"
              inputMode="numeric"
            />
          </label>
          <button type="submit" className={btn.primary} disabled={busy}>
            {busy ? <Spinner /> : null} Create key
          </button>
        </form>
      </Card>

      <Card title="Keys" subtitle={`${keys.length} total`} bodyClassName="p-0">
        {keys.length === 0 ? (
          <div className="p-5">
            <Empty title="No API keys yet" hint="Create one to call /v1/chat/completions from your own code." />
          </div>
        ) : (
          <table className="w-full text-sm">
            <thead>
              <tr className="border-b border-white/[0.06] text-left text-[11px] uppercase tracking-wider text-zinc-500">
                <th className="px-5 py-2.5 font-medium">Name</th>
                <th className="px-3 py-2.5 font-medium">Prefix</th>
                <th className="px-3 py-2.5 font-medium">Limit</th>
                <th className="px-3 py-2.5 font-medium">Last used</th>
                <th className="px-3 py-2.5 font-medium">Created</th>
                <th className="px-5 py-2.5 text-right font-medium">Action</th>
              </tr>
            </thead>
            <tbody>
              {keys.map((key) => (
                <tr key={key.id} className="border-b border-white/[0.03] last:border-0">
                  <td className="px-5 py-3">
                    <span className="text-zinc-200">{key.name}</span>
                    {!key.isActive && (
                      <span className="ml-2">
                        <Badge tone="bad">revoked</Badge>
                      </span>
                    )}
                  </td>
                  <td className="px-3 py-3 font-mono text-xs text-zinc-400">{key.keyPrefix}…</td>
                  <td className="px-3 py-3 text-zinc-400">
                    {key.rateLimitPerMinute ? `${key.rateLimitPerMinute}/min` : "—"}
                  </td>
                  <td className="px-3 py-3 text-zinc-500">{relativeTime(key.lastUsedAt)}</td>
                  <td className="px-3 py-3 text-zinc-500">{formatDate(key.createdAt)}</td>
                  <td className="px-5 py-3 text-right">
                    {key.isActive && (
                      <button className={btn.danger} onClick={() => revoke(key.id)}>
                        Revoke
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>

      <Card title="Quick test" subtitle="PowerShell">
        <pre className="overflow-auto rounded-lg border border-white/[0.06] bg-black/50 p-3 font-mono text-[11px] leading-relaxed text-zinc-400">
{`$key = "rudra_..."
Invoke-RestMethod http://localhost:5080/v1/chat/completions \`
  -Method Post -ContentType "application/json" \`
  -Headers @{ Authorization = "Bearer $key" } \`
  -Body '{"model":"qwen3-0.6b-q4_k_m","messages":[{"role":"user","content":"Hello"}]}'`}
        </pre>
      </Card>
    </div>
  );
}
