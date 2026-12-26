export type Model = {
  id: string;
  slug: string;
  displayName: string;
  quantization: string | null;
  sizeBytes: number;
  contextLength: number;
  isEnabled: boolean;
  loaded: boolean;
  lastLoadedAt: string | null;
};

/** One version of a model on Hugging Face that can be downloaded. */
export type HubFile = {
  file: string;
  name: string;
  quantization: string | null;
  sizeBytes: number;
  /** The one that was asked for, or the best choice for this server. */
  recommended: boolean;
  installed: boolean;
};

export type HubRepo = { id: string; downloads: number; needsPermission: boolean };

/** Files of one repository, or the repositories to choose from. */
export type HubReply = { repo: string | null; files: HubFile[]; repos: HubRepo[] };

export type ModelDownload = {
  repo: string;
  file: string;
  state: "downloading" | "checking" | "loading" | "done" | "failed" | "cancelled";
  receivedBytes: number;
  totalBytes: number;
  bytesPerSecond: number | null;
  error: string | null;
  modelId: string | null;
  active: boolean;
};

export type InferenceStatus = {
  running: boolean;
  modelSlug: string | null;
  modelId: string | null;
  port: number;
  pid: number | null;
  startedAt: string | null;
  /** False while the weights are still loading. */
  ready: boolean;
  /** Why the last load failed, if it did. */
  lastError: string | null;
  /** Tokens one request can use in the running model, or null when none runs. */
  contextSize: number | null;
};

export type ChatSession = {
  id: string;
  title: string;
  isArchived: boolean;
  useKnowledge: boolean;
  createdAt: string;
  updatedAt: string;
  modelSlug: string | null;
  messageCount: number;
};

export type ChatMessage = {
  id: string;
  role: "user" | "assistant" | "system" | "tool";
  content: string;
  reasoningContent: string | null;
  promptTokens: number | null;
  completionTokens: number | null;
  createdAt: string;
};

export type ApiKey = {
  id: string;
  name: string;
  keyPrefix: string;
  rateLimitPerMinute: number | null;
  isActive: boolean;
  createdAt: string;
  lastUsedAt: string | null;
  revokedAt: string | null;
};

export type UsageLog = {
  id: number;
  endpoint: string;
  statusCode: number;
  promptTokens: number;
  completionTokens: number;
  totalTokens: number;
  durationMs: number;
  createdAt: string;
  keyName: string | null;
};

export type AppSettings = {
  contextSize: number;
  gpuLayers: number;
  /** 0 means automatic. */
  threads: number;
  temperature: number;
  maxTokens: number;
  enableThinking: boolean;
  systemPrompt: string;
  /** "en" answers in English by default; "auto" follows the user's language. */
  responseLanguage: "en" | "auto";
};

/** Payload of the final "done" event of a chat stream. */
export type ChatDone = {
  messageId: string;
  promptTokens: number;
  completionTokens: number;
  durationMs: number;
  /** "length" means the answer hit the token limit and was cut off. */
  finishReason: "stop" | "length";
  /** True when older messages were left out so the prompt fits the context. */
  trimmed: boolean;
};

export type Dashboard = {
  inference: InferenceStatus;
  models: { total: number; loaded: string | null };
  apiKeys: { active: number };
  totals: {
    requests: number;
    promptTokens: number;
    completionTokens: number;
    tokens: number;
    sessions: number;
    messages: number;
  };
  settings: AppSettings;
  system: {
    os: string;
    framework: string;
    processorCount: number;
    totalMemoryMb: number;
    availableMemoryMb: number;
    processMemoryMb: number;
    loadAverage1m: number | null;
    uptimeHours: number;
  };
  recent: {
    id: number;
    endpoint: string;
    statusCode: number;
    promptTokens: number;
    completionTokens: number;
    durationMs: number;
    createdAt: string;
  }[];
};

export type KnowledgeDocument = {
  id: string;
  title: string;
  fileName: string;
  sizeBytes: number;
  chunkCount: number;
  createdAt: string;
};

export type WorkspaceRootInfo = {
  root: string;
  displayRoot: string;
  exists: boolean;
  writable: boolean;
  maxFileBytes: number;
  maxReadChars: number;
  requiredContextSize: number;
};

export type WorkspaceEntry = {
  name: string;
  path: string;
  isDirectory: boolean;
  bytes: number;
  modifiedAt: string;
};

export type WorkspaceFileContent = {
  path: string;
  content: string;
  hash: string;
  bytes: number;
  modifiedAt: string;
  truncated: boolean;
};

export type WorkspaceChange = {
  id: string;
  path: string;
  previousPath: string | null;
  kind: "Create" | "Update" | "Delete" | "Rename" | "ManualUpdate";
  bytes: number;
  createdAt: string;
  isUndone: boolean;
  afterHash: string | null;
};

export type WorkspacePlanItem = {
  path: string;
  purpose: string;
};

export type WorkspaceRun = {
  id: string;
  projectPath: string;
  prompt: string;
  mode: "chat" | "build";
  status:
    | "Queued"
    | "Planning"
    | "AwaitingPlanApproval"
    | "Running"
    | "Completed"
    | "Failed"
    | "Cancelled";
  plan: WorkspacePlanItem[] | null;
  modelSlug: string | null;
  error: string | null;
  promptTokens: number;
  completionTokens: number;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
};

export type WorkspaceStep = {
  id: string;
  index: number;
  kind: "note" | "action" | "observation" | "file" | "plan" | "error";
  path: string | null;
  summary: string;
  detail: string | null;
  createdAt: string;
};
