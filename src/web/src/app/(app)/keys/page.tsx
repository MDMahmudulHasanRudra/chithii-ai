"use client";

import { useRef, useState } from "react";
import { api, formatDate, relativeTime } from "@/lib/api";
import type { ApiKey } from "@/lib/types";
import { copyText } from "@/components/admin/copy";
import { ConfirmDialog, Dialog } from "@/components/admin/Dialog";
import { Loading, LoadFailed, Messages } from "@/components/admin/feedback";
import { FormField, field, focusFirstError } from "@/components/admin/FormField";
import { errorText, useRemote } from "@/components/admin/remote";
import { keyNameError, parseWhole, rateLimitError } from "@/components/admin/validation";
import { Badge, Card, CodeBlock, Empty, Icon, PageHeader, Spinner, btn, td, th } from "@/components/ui";

type NewKey = { name: string; plaintext: string };

export default function ApiKeysPage() {
  const { data: keys, error: listError, refresh } = useRemote<ApiKey[]>(
    "/api/apikeys",
    "Could not load the keys."
  );
  const [created, setCreated] = useState<NewKey | null>(null);
  const [revoking, setRevoking] = useState<ApiKey | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  async function revoke(key: ApiKey) {
    await api(`/api/apikeys/${key.id}`, { method: "DELETE" });
    setNotice(`Revoked ${key.name}.`);
    await refresh();
  }

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="access"
        title="API keys"
        description="Keys let your own programs call the OpenAI-compatible /v1 API. A key is shown once, when you create it."
      />

      <Messages error={keys ? listError : null} notice={notice} />

      <CreateKey
        onCreated={(key) => {
          setNotice(null);
          setCreated(key);
          void refresh();
        }}
      />

      <Card
        title="Issued keys"
        subtitle={keys ? `${keys.filter((key) => key.isActive).length} active, ${keys.length} in total` : undefined}
        bodyClassName={keys?.length ? "p-0" : "p-4"}
      >
        {!keys ? (
          listError ? (
            <LoadFailed message={listError} onRetry={refresh} />
          ) : (
            <Loading label="Loading keys…" />
          )
        ) : keys.length === 0 ? (
          <Empty title="No API keys yet" hint="Create one to call /v1/chat/completions from your own code." />
        ) : (
          <table className="w-full">
            <thead>
              <tr>
                <th className={th}>Name</th>
                <th className={`${th} hidden sm:table-cell`}>Starts with</th>
                <th className={`${th} hidden !text-right md:table-cell`}>Limit</th>
                <th className={`${th} hidden sm:table-cell`}>Last used</th>
                <th className={`${th} hidden lg:table-cell`}>Created</th>
                <th className={`${th} !text-right`}>State</th>
              </tr>
            </thead>
            <tbody>
              {keys.map((key) => (
                <tr
                  key={key.id}
                  className={`transition-colors ${key.isActive ? "hover:bg-raised/30" : "bg-shell/40"}`}
                >
                  <td className={`${td} break-words ${key.isActive ? "text-fg" : "text-muted"}`}>
                    <span className="[overflow-wrap:anywhere]">{key.name}</span>
                    <span className="mt-0.5 block text-[11.5px] text-muted sm:hidden">
                      <span className="font-mono">{key.keyPrefix}…</span> · {usedText(key)}
                    </span>
                  </td>
                  <td className={`${td} hidden font-mono text-[11.5px] text-muted sm:table-cell`}>
                    {key.keyPrefix}…
                  </td>
                  <td
                    className={`${td} hidden whitespace-nowrap text-right font-mono text-[11.5px] text-muted md:table-cell`}
                  >
                    {key.rateLimitPerMinute ? `${key.rateLimitPerMinute.toLocaleString()} / min` : "None"}
                  </td>
                  <td className={`${td} hidden text-[12px] text-muted sm:table-cell`}>
                    {key.lastUsedAt ? relativeTime(key.lastUsedAt) : "Never"}
                  </td>
                  <td className={`${td} hidden whitespace-nowrap text-[12px] text-muted lg:table-cell`}>
                    {formatDate(key.createdAt)}
                  </td>
                  <td className={`${td} whitespace-nowrap text-right`}>
                    {key.isActive ? (
                      <button
                        type="button"
                        className={btn.danger}
                        aria-label={`Revoke ${key.name}`}
                        onClick={() => setRevoking(key)}
                      >
                        Revoke
                      </button>
                    ) : (
                      <Badge>Revoked</Badge>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>

      <Card title="Quick test" subtitle="PowerShell. The request has the same shape as for OpenAI.">
        <CodeBlock>
          {`$key = "rudra_..."
Invoke-RestMethod http://localhost:5080/v1/chat/completions \`
  -Method Post -ContentType "application/json" \`
  -Headers @{ Authorization = "Bearer $key" } \`
  -Body '{"messages":[{"role":"user","content":"Hello"}]}'`}
        </CodeBlock>
        <p className="mt-2.5 text-[12px] leading-relaxed text-muted">
          Port 5080 answers only on the server itself. From another container in the same Docker network use{" "}
          <span className="font-mono text-fg/90">http://backend:8080/v1</span>.
        </p>
      </Card>

      {created && <NewKeyDialog created={created} onClose={() => setCreated(null)} />}

      {revoking && (
        <ConfirmDialog
          title={`Revoke ${revoking.name}?`}
          confirmLabel="Revoke key"
          onConfirm={() => revoke(revoking)}
          onClose={() => setRevoking(null)}
        >
          <p>
            Programs that use this key ({revoking.keyPrefix}…) stop working right away. A revoked key cannot
            be turned on again.
          </p>
        </ConfirmDialog>
      )}
    </div>
  );
}

function usedText(key: ApiKey): string {
  return key.lastUsedAt ? `used ${relativeTime(key.lastUsedAt)}` : "never used";
}

function CreateKey({ onCreated }: { onCreated: (key: NewKey) => void }) {
  const [name, setName] = useState("");
  const [limit, setLimit] = useState("");
  const [submitted, setSubmitted] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const lock = useRef(false);

  const nameProblem = keyNameError(name);
  const limitProblem = rateLimitError(limit);

  async function create(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (lock.current) return;
    setSubmitted(true);
    setError(null);
    if (nameProblem || limitProblem) {
      focusFirstError(event.currentTarget);
      return;
    }

    lock.current = true;
    setBusy(true);
    try {
      const result = await api<{ plaintext: string }>("/api/apikeys", {
        method: "POST",
        json: { name: name.trim(), rateLimitPerMinute: parseWhole(limit) },
      });
      onCreated({ name: name.trim(), plaintext: result.plaintext });
      setName("");
      setLimit("");
      setSubmitted(false);
    } catch (err) {
      setError(errorText(err, "Could not create the key."));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  }

  return (
    <Card title="Create a key">
      <form onSubmit={create} noValidate className="space-y-3">
        <div className="grid items-start gap-3 sm:grid-cols-[minmax(0,1fr)_11rem_auto]">
          <FormField
            label="Name"
            hint="Where the key is used, so you can find it later."
            error={submitted || name.length > 100 ? nameProblem : null}
          >
            {(props) => (
              <input
                {...props}
                className={field}
                value={name}
                onChange={(event) => setName(event.target.value)}
                placeholder="Production bot"
                autoComplete="off"
              />
            )}
          </FormField>
          <FormField label="Requests per minute" hint="Optional. Empty means no limit." error={limitProblem}>
            {(props) => (
              <input
                {...props}
                className={`${field} font-mono`}
                value={limit}
                onChange={(event) => setLimit(event.target.value)}
                placeholder="No limit"
                inputMode="numeric"
                autoComplete="off"
              />
            )}
          </FormField>
          <button type="submit" className={`${btn.primary} sm:mt-[1.6rem]`} disabled={busy}>
            {busy ? <Spinner /> : <Icon name="plus" className="h-3.5 w-3.5" />} Create key
          </button>
        </div>
        <Messages error={error} />
      </form>
    </Card>
  );
}

function NewKeyDialog({ created, onClose }: { created: NewKey; onClose: () => void }) {
  const [copyState, setCopyState] = useState<"none" | "copied" | "failed">("none");
  const [warned, setWarned] = useState(false);
  const codeRef = useRef<HTMLElement>(null);

  async function copy() {
    const copied = await copyText(created.plaintext);
    setCopyState(copied ? "copied" : "failed");
    if (copied || !codeRef.current) return;
    window.getSelection()?.selectAllChildren(codeRef.current);
  }

  function close() {
    if (copyState === "copied" || warned) onClose();
    else setWarned(true);
  }

  return (
    <Dialog title={`New key: ${created.name}`} className="max-w-lg" closeOnBackdrop={false} onClose={close}>
      <div className="space-y-3 px-4 py-3.5">
        <p className="text-[13px] leading-relaxed text-fg">
          Copy the key and store it somewhere safe. This is the only time it is shown.
        </p>
        <code
          ref={codeRef}
          className="block select-all break-all rounded-lg border border-line bg-shell px-3 py-2.5 font-mono text-[12.5px] text-accent"
        >
          {created.plaintext}
        </code>
        <p
          role="status"
          className={`min-h-[1.2rem] text-[12px] ${copyState === "copied" ? "text-accent" : "text-warn"}`}
        >
          {copyState === "copied" && "Copied."}
          {copyState === "failed" && "The browser blocked copying. The key is selected: copy it by hand."}
          {copyState === "none" && warned && "You have not copied the key yet. Close again to leave without it."}
        </p>
      </div>
      <div className="flex flex-wrap justify-end gap-2 border-t border-line px-4 py-3">
        <button type="button" className={btn.ghost} onClick={close}>
          I have saved it
        </button>
        <button type="button" data-autofocus className={btn.primary} onClick={() => void copy()}>
          <Icon name={copyState === "copied" ? "check" : "copy"} className="h-3.5 w-3.5" />
          Copy key
        </button>
      </div>
    </Dialog>
  );
}
