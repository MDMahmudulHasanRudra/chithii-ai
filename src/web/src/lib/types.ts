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

export type InferenceStatus = {
  running: boolean;
  modelSlug: string | null;
  modelId: string | null;
  port: number;
  pid: number | null;
  startedAt: string | null;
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
  threads: number;
  temperature: number;
  maxTokens: number;
  enableThinking: boolean;
  systemPrompt: string;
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
