"use client";

import { useRef, useState } from "react";
import { Dialog } from "@/components/admin/Dialog";
import { Messages } from "@/components/admin/feedback";
import { FormField, field, focusFirstError } from "@/components/admin/FormField";
import { errorText } from "@/components/admin/remote";
import { pathError } from "@/components/admin/validation";
import { Spinner, btn } from "@/components/ui";

/** Asks for the path of a new file or folder inside the project. */
export default function PathDialog({
  kind,
  onCreate,
  onClose,
}: {
  kind: "file" | "folder";
  onCreate: (path: string) => Promise<void>;
  onClose: () => void;
}) {
  const [path, setPath] = useState("");
  const [submitted, setSubmitted] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const lock = useRef(false);
  const problem = pathError(path);

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (lock.current) return;
    setSubmitted(true);
    setError(null);
    if (problem) {
      focusFirstError(event.currentTarget);
      return;
    }

    lock.current = true;
    setBusy(true);
    try {
      await onCreate(path.trim().replace(/\\/g, "/").replace(/^(\.\/)+/, ""));
      onClose();
    } catch (err) {
      setError(errorText(err, `Could not create the ${kind}.`));
      setBusy(false);
    } finally {
      lock.current = false;
    }
  }

  return (
    <Dialog title={kind === "file" ? "New file" : "New folder"} closeOnBackdrop={false} onClose={onClose}>
      <form onSubmit={submit} noValidate>
        <div className="space-y-3 px-4 py-3.5">
          <FormField
            label="Path in the project"
            hint="Missing folders in the path are created too."
            error={submitted ? problem : null}
          >
            {(props) => (
              <input
                {...props}
                data-autofocus
                className={`${field} font-mono`}
                value={path}
                onChange={(event) => setPath(event.target.value)}
                placeholder={kind === "file" ? "src/index.html" : "src/images"}
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
              />
            )}
          </FormField>
          <Messages error={error} />
        </div>
        <div className="flex justify-end gap-2 border-t border-line px-4 py-3">
          <button type="button" className={btn.ghost} onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className={btn.primary} disabled={busy}>
            {busy && <Spinner />}
            {kind === "file" ? "Create file" : "Create folder"}
          </button>
        </div>
      </form>
    </Dialog>
  );
}
