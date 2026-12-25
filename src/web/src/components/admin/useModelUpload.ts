"use client";

import { useEffect, useRef, useState } from "react";
import { API_BASE, formatBytes } from "@/lib/api";

const MAX_BYTES = 8 * 1024 ** 3;

export type ModelUpload = {
  name: string;
  sent: number;
  total: number;
  /** Seconds left at the average speed so far, or null while it is too early to tell. */
  secondsLeft: number | null;
};

/** Checks that need no upload: the name, the size and the "GGUF" marker at the start. */
export async function modelFileError(file: File): Promise<string | null> {
  if (!file.name.toLowerCase().endsWith(".gguf")) return "Only .gguf files can be imported.";
  if (/mmproj|-\d{5}-of-\d{5}\.gguf$/i.test(file.name)) {
    return `${file.name} is only one part of a model. Copy all its files into the models folder and press Rescan.`;
  }
  if (file.size > MAX_BYTES) {
    return `${file.name} is ${formatBytes(file.size)}. The limit is 8 GB: copy it into the models folder and press Rescan.`;
  }
  const marker = await file.slice(0, 4).text();
  return marker === "GGUF" ? null : `${file.name} is not a valid GGUF file.`;
}

/** Uploads one model file with progress. fetch() cannot report upload progress, XMLHttpRequest can. */
export function useModelUpload(onFinished: (result: { notice?: string; error?: string }) => void) {
  const [upload, setUpload] = useState<ModelUpload | null>(null);
  const request = useRef<XMLHttpRequest | null>(null);

  useEffect(() => () => request.current?.abort(), []);

  function start(file: File) {
    if (request.current) return;

    const xhr = new XMLHttpRequest();
    const startedAt = Date.now();
    let shownAt = 0;
    let allSent = false;
    request.current = xhr;
    setUpload({ name: file.name, sent: 0, total: file.size, secondsLeft: null });

    const finish = (result: { notice?: string; error?: string }) => {
      request.current = null;
      setUpload(null);
      onFinished(result);
    };

    xhr.upload.onprogress = (event) => {
      const now = Date.now();
      if (now - shownAt < 250 && event.loaded < event.total) return;
      shownAt = now;
      const elapsed = (now - startedAt) / 1000;
      setUpload({
        name: file.name,
        sent: event.loaded,
        total: event.total,
        secondsLeft:
          elapsed > 3 && event.loaded > 0
            ? Math.ceil(((event.total - event.loaded) * elapsed) / event.loaded)
            : null,
      });
    };
    xhr.upload.onload = () => {
      allSent = true;
    };

    xhr.onload = () => {
      let message: string | undefined;
      try {
        message = (JSON.parse(xhr.responseText) as { message?: string }).message;
      } catch {
        /* the proxy answers with plain text */
      }

      if (xhr.status >= 200 && xhr.status < 300) finish({ notice: message ?? `Imported ${file.name}.` });
      else if (xhr.status === 401) finish({ error: "Your session has ended. Sign in and try again." });
      else if (message) finish({ error: message });
      else if (allSent) {
        finish({
          error: `The server did not confirm ${file.name}. It may still be saving the file: press Rescan in a minute.`,
        });
      } else finish({ error: `The upload of ${file.name} failed (error ${xhr.status}).` });
    };
    xhr.onerror = () => finish({ error: `The upload of ${file.name} was interrupted.` });
    xhr.onabort = () => finish({ notice: "Upload cancelled." });

    const form = new FormData();
    form.append("file", file);
    xhr.open("POST", `${API_BASE}/api/models/import`);
    xhr.withCredentials = true;
    xhr.send(form);
  }

  return { upload, start, cancel: () => request.current?.abort() };
}
