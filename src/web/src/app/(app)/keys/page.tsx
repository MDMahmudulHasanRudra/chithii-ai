"use client";

import { useCallback, useEffect, useState } from "react";
import { api, formatDate, relativeTime } from "@/lib/api";
import type { ApiKey } from "@/lib/types";
import {
  Badge,
  Card,
  CodeBlock,
  Empty,
  ErrorNote,
  Field,
  Icon,
  PageHeader,
  Spinner,
  btn,
  input,
  td,
  th,
} from "@/components/ui";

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
    let alive = true;
    api<ApiKey[]>("/api/apikeys")
      .then((list) => {
        if (!alive) return;
        setKeys(list);
        setError(null);
      })
      .catch((err) => {
        if (!alive) return;
        setError(err instanceof Error ? err.message : "Failed to load keys");
      });
    return () => {
      alive = false;
    };
  }, []);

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
    <div className="space-y-5">
      <PageHeader
        eyebrow="access"
        title="API keys"
        description="Bearer credentials for the OpenAI-compatible /v1 surface. The plaintext key is shown once and stored only as a SHA-256 hash."
      />

      <ErrorNote message={error} />

      {plaintext && (
        <div className="rounded-card border border-accent/35 bg-accent/[0.07] p-4">
          <div className="flex items-center gap-2">
            <Icon name="check" className="h-4 w-4 text-accent" />
            <p className="text-[12.5px] font-medium text-accent">
              Copy this key now — it will not be shown again.
            </p>
          </div>
          <div className="mt-2.5 flex flex-wrap items-center gap-2">
            <code className="min-w-0 flex-1 break-all rounded-md border border-line bg-shell px-3 py-2 font-mono text-[11.5px] text-accent/90">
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
              <Icon name={copied ? "check" : "copy"} className="h-3.5 w-3.5" />
              {copied ? "Copied" : "Copy"}
            </button>
            <button className={btn.subtle} onClick={() => setPlaintext(null)}>
              Done
            </button>
          </div>
        </div>
      )}

      <Card title="Create key" subtitle="Rate limit is optional — requests per minute per key">
        <form onSubmit={create} className="flex flex-wrap items-end gap-3">
          <div className="min-w-[13rem] flex-1">
            <Field label="Name">
              <input
                className={input}
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="Production bot"
                required
              />
            </Field>
          </div>
          <div className="w-32">
            <Field label="Rate limit">
              <input
                className={input}
                value={limit}
                onChange={(e) => setLimit(e.target.value.replace(/\D/g, ""))}
                placeholder="none"
                inputMode="numeric"
              />
            </Field>
          </div>
          <button type="submit" className={btn.primary} disabled={busy}>
            {busy ? <Spinner /> : <Icon name="plus" className="h-3.5 w-3.5" />} Create key
          </button>
        </form>
      </Card>

      <Card
        title="Issued keys"
        subtitle={`${keys.filter((key) => key.isActive).length} active · ${keys.length} total`}
        bodyClassName="p-0"
      >
        {keys.length === 0 ? (
          <div className="p-4">
            <Empty
              title="No API keys yet"
              hint="Create one to call /v1/chat/completions from your own code."
            />
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[46rem]">
              <thead>
                <tr>
                  <th className={th}>Name</th>
                  <th className={th}>Prefix</th>
                  <th className={th}>Limit</th>
                  <th className={th}>Last used</th>
                  <th className={th}>Created</th>
                  <th className={`${th} text-right`}>Action</th>
                </tr>
              </thead>
              <tbody>
                {keys.map((key) => (
                  <tr key={key.id} className="transition-colors hover:bg-raised/30">
                    <td className={td}>
                      <span className="flex items-center gap-2">
                        <span className="text-fg">{key.name}</span>
                        {!key.isActive && <Badge tone="bad">revoked</Badge>}
                      </span>
                    </td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>{key.keyPrefix}…</td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>
                      {key.rateLimitPerMinute ? `${key.rateLimitPerMinute}/min` : "—"}
                    </td>
                    <td className={`${td} text-[12px] text-muted`}>{relativeTime(key.lastUsedAt)}</td>
                    <td className={`${td} text-[12px] text-muted`}>{formatDate(key.createdAt)}</td>
                    <td className={`${td} text-right`}>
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
          </div>
        )}
      </Card>

      <Card title="Quick test" subtitle="PowerShell · same request shape as OpenAI">
        <CodeBlock>
{`$key = "rudra_..."
Invoke-RestMethod http://localhost:5080/v1/chat/completions \`
  -Method Post -ContentType "application/json" \`
  -Headers @{ Authorization = "Bearer $key" } \`
  -Body '{"model":"qwen3-0.6b-q4_k_m","messages":[{"role":"user","content":"Hello"}]}'`}
        </CodeBlock>
        <p className="mt-2.5 text-[11.5px] text-muted/70">
          Port 5080 is bound to loopback only. From inside the Docker network use{" "}
          <span className="font-mono text-fg/80">http://backend:8080/v1</span>.
        </p>
      </Card>
    </div>
  );
}
