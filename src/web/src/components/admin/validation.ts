import type { AppSettings } from "@/lib/types";

/* ----------------------------------------------------------------- numbers */

/** Returns the whole number in `text`, or null when it is empty or not one. */
export function parseWhole(text: string): number | null {
  const value = text.trim();
  return /^\d{1,9}$/.test(value) ? Number(value) : null;
}

function wholeError(text: string, min: number, max: number): string | null {
  const value = parseWhole(text);
  return value === null || value < min || value > max
    ? `Enter a whole number from ${min} to ${max}.`
    : null;
}

/* ---------------------------------------------------------------- settings */

/** Numbers stay text while the user types, so an empty field is never saved as 0. */
export type SettingsForm = Omit<
  AppSettings,
  "contextSize" | "gpuLayers" | "threads" | "temperature" | "maxTokens"
> & {
  contextSize: string;
  gpuLayers: string;
  threads: string;
  temperature: string;
  maxTokens: string;
};

export type SettingsErrors = Partial<Record<keyof SettingsForm, string>>;

export const SYSTEM_PROMPT_MAX = 8000;

export function toForm(settings: AppSettings): SettingsForm {
  return {
    ...settings,
    responseLanguage: settings.responseLanguage === "auto" ? "auto" : "en",
    contextSize: String(settings.contextSize),
    gpuLayers: String(settings.gpuLayers),
    threads: String(settings.threads),
    temperature: String(settings.temperature),
    maxTokens: String(settings.maxTokens),
  };
}

/** Returns the settings to send, or the problems that stop them from being saved. */
export function readForm(form: SettingsForm): { settings: AppSettings | null; errors: SettingsErrors } {
  const errors: SettingsErrors = {};
  const note = (key: keyof SettingsForm, problem: string | null) => {
    if (problem) errors[key] = problem;
  };

  note("contextSize", wholeError(form.contextSize, 256, 131072));
  note("gpuLayers", wholeError(form.gpuLayers, 0, 999));
  note("threads", wholeError(form.threads, 0, 256));

  const temperature = form.temperature.trim() === "" ? NaN : Number(form.temperature);
  if (!(temperature >= 0 && temperature <= 2)) note("temperature", "Enter a number from 0 to 2.");

  const maxTokens = parseWhole(form.maxTokens);
  const contextSize = parseWhole(form.contextSize);
  if (maxTokens === null || maxTokens < 1) {
    note("maxTokens", "Enter a whole number, 1 or more.");
  } else if (contextSize !== null && maxTokens >= contextSize) {
    note("maxTokens", `Must be below the context size (${contextSize}).`);
  }

  if (form.systemPrompt.length > SYSTEM_PROMPT_MAX) {
    note("systemPrompt", `Use at most ${SYSTEM_PROMPT_MAX} characters. Now ${form.systemPrompt.length}.`);
  }

  if (Object.keys(errors).length > 0) return { settings: null, errors };

  return {
    errors,
    settings: {
      ...form,
      contextSize: Number(form.contextSize),
      gpuLayers: Number(form.gpuLayers),
      threads: Number(form.threads),
      temperature,
      maxTokens: Number(form.maxTokens),
    },
  };
}

/* ---------------------------------------------------------------- API keys */

export function keyNameError(name: string): string | null {
  const length = name.trim().length;
  if (length === 0) return "Enter a name.";
  return length > 100 ? `Use at most 100 characters. Now ${length}.` : null;
}

/** The limit is optional; an empty field means no limit. */
export function rateLimitError(text: string): string | null {
  return text.trim() === "" ? null : wholeError(text, 1, 100000);
}

/* --------------------------------------------------------------- knowledge */

export const KNOWLEDGE_TYPES = [".txt", ".md", ".markdown", ".json", ".csv", ".log"];
export const KNOWLEDGE_MAX_BYTES = 8 * 1024 * 1024;
export const TITLE_MAX = 200;

/** Checks name and size. The API uses the file name without its extension as the title. */
export function knowledgeFileError(name: string, size: number): string | null {
  const dot = name.lastIndexOf(".");
  const extension = dot < 0 ? "" : name.slice(dot).toLowerCase();
  if (!KNOWLEDGE_TYPES.includes(extension)) return `Not a text file. Use ${KNOWLEDGE_TYPES.join(" ")}.`;
  if (size === 0) return "The file is empty.";
  if (size > KNOWLEDGE_MAX_BYTES) return "Larger than 8 MB.";
  return dot > TITLE_MAX ? `The file name is longer than ${TITLE_MAX} characters.` : null;
}

/* --------------------------------------------------------------- workspace */

/** Mirrors the path rules of the API, for a path relative to the project. */
export function pathError(value: string): string | null {
  const path = value.trim().replace(/\\/g, "/").replace(/^(\.\/)+/, "");
  if (path === "" || path === ".") return "Enter a path.";
  if (path.startsWith("/") || /^[a-z]:/i.test(path)) return "Use a path inside the project, like src/app.js.";
  if (path.endsWith("/")) return "Enter a name after the last slash.";
  if (/[:*?"<>|]/.test(path)) return "The path contains a character that is not allowed.";

  const segments = path.split("/").filter(Boolean);
  if (segments.some((segment) => segment === "." || segment === "..")) return "Do not use . or .. in the path.";
  if (segments.some((segment) => /[ .]$/.test(segment))) return "A name cannot end with a space or a dot.";
  return null;
}

/** One entry per planned file: the problem with it, or null. */
export function planErrors(files: { path: string }[]): (string | null)[] {
  const seen = new Set<string>();
  return files.map((file) => {
    const problem = pathError(file.path);
    if (problem) return problem;
    const key = file.path.trim().replace(/\\/g, "/").replace(/^(\.\/)+/, "").toLowerCase();
    if (seen.has(key)) return "This file is already in the plan.";
    seen.add(key);
    return null;
  });
}
