import type { ReactNode } from "react";

/* ------------------------------------------------------------------ buttons */

export const btn = {
  primary:
    "inline-flex items-center justify-center gap-2 rounded-lg bg-accent px-3.5 py-2 text-[13px] font-semibold text-accent-ink transition-colors duration-150 hover:bg-accent-strong disabled:cursor-not-allowed disabled:opacity-40 pointer-coarse:min-h-10",
  ghost:
    "inline-flex items-center justify-center gap-2 rounded-lg border border-line bg-raised/50 px-3.5 py-2 text-[13px] font-medium text-muted transition-colors duration-150 hover:border-line-strong hover:bg-raised hover:text-fg disabled:cursor-not-allowed disabled:opacity-40 pointer-coarse:min-h-10",
  subtle:
    "inline-flex items-center justify-center gap-1.5 rounded-md px-2 py-1 text-[12px] font-medium text-muted transition-colors duration-150 hover:bg-raised hover:text-fg disabled:opacity-40 pointer-coarse:min-h-10",
  danger:
    "inline-flex items-center justify-center gap-1.5 rounded-lg border border-danger/35 bg-danger/10 px-2.5 py-1.5 text-[12px] font-medium text-danger transition-colors duration-150 hover:border-danger/60 hover:bg-danger/15 disabled:opacity-40 pointer-coarse:min-h-10",
} as const;

// 16px on touch screens: iOS zooms the page into any smaller field.
export const input =
  "w-full rounded-lg border border-line bg-shell px-3 py-2 text-[13px] text-fg outline-none transition-colors duration-150 placeholder:text-muted/85 hover:border-line-strong focus:border-accent/70 focus:ring-2 focus:ring-accent/25 disabled:opacity-50 pointer-coarse:min-h-10 pointer-coarse:text-[16px]";

export const th =
  "border-b border-line px-3 py-2 text-left text-[10.5px] font-semibold uppercase tracking-[0.12em] text-muted first:pl-4 last:pr-4";
export const td = "border-b border-line/60 px-3 py-2.5 text-[13px] first:pl-4 last:pr-4";

/* -------------------------------------------------------------------- icons */

const paths = {
  dashboard: (
    <>
      <rect x="3" y="3" width="7.5" height="7.5" rx="1.6" />
      <rect x="13.5" y="3" width="7.5" height="4.5" rx="1.6" />
      <rect x="13.5" y="10.5" width="7.5" height="10.5" rx="1.6" />
      <rect x="3" y="13.5" width="7.5" height="7.5" rx="1.6" />
    </>
  ),
  chat: <path d="M21 11.5a8 8 0 0 1-8 8H8l-4.5 2.5V16A8 8 0 0 1 11.5 4h1.5a8 8 0 0 1 8 7.5Z" />,
  models: (
    <>
      <path d="M12 3 20 7.5v9L12 21 4 16.5v-9L12 3Z" />
      <path d="M12 12l8-4.5M12 12v9M12 12 4 7.5" />
    </>
  ),
  knowledge: (
    <>
      <path d="M4 5.5A2.5 2.5 0 0 1 6.5 3H11v18H6.5A2.5 2.5 0 0 1 4 18.5v-13Z" />
      <path d="M20 5.5A2.5 2.5 0 0 0 17.5 3H13v18h4.5A2.5 2.5 0 0 0 20 18.5v-13Z" />
    </>
  ),
  keys: (
    <>
      <circle cx="8" cy="15" r="4" />
      <path d="m10.8 12.2 7.7-7.7M15.5 4.5l3 3M18.5 7.5l-2 2" />
    </>
  ),
  usage: (
    <>
      <path d="M3 3v18h18" />
      <path d="M7.5 17v-5M12 17V7M16.5 17v-8" />
    </>
  ),
  settings: (
    <>
      <circle cx="12" cy="12" r="3.2" />
      <path d="M12 2.5v3M12 18.5v3M4.2 7l2.6 1.5M17.2 15.5l2.6 1.5M4.2 17l2.6-1.5M17.2 8.5 19.8 7" />
    </>
  ),
  logout: (
    <>
      <path d="M9 21H5.5A2.5 2.5 0 0 1 3 18.5v-13A2.5 2.5 0 0 1 5.5 3H9" />
      <path d="m16 16.5 4.5-4.5L16 7.5M20.5 12H9" />
    </>
  ),
  plus: <path d="M12 5v14M5 12h14" />,
  trash: (
    <>
      <path d="M3.5 6.5h17M9 6.5V4h6v2.5M18.5 6.5 17.5 21h-11L5.5 6.5" />
      <path d="M10 10.5v6M14 10.5v6" />
    </>
  ),
  refresh: (
    <>
      <path d="M20.5 12a8.5 8.5 0 1 1-2.8-6.3" />
      <path d="M20.5 3.5V9H15" />
    </>
  ),
  upload: <path d="M12 16V4M7.5 8.5 12 4l4.5 4.5M4 20h16" />,
  copy: (
    <>
      <rect x="9" y="9" width="12" height="12" rx="2" />
      <path d="M15 5.5A2.5 2.5 0 0 0 12.5 3h-7A2.5 2.5 0 0 0 3 5.5v7A2.5 2.5 0 0 0 5.5 15" />
    </>
  ),
  check: <path d="m20 6.5-10.5 11L4 12" />,
  arrow: <path d="M4.5 12h15M14 6.5l5.5 5.5-5.5 5.5" />,
  search: (
    <>
      <circle cx="11" cy="11" r="7" />
      <path d="m20.5 20.5-4.6-4.6" />
    </>
  ),
  warning: (
    <>
      <path d="M12 3.5 22 20.5H2L12 3.5Z" />
      <path d="M12 9.5v5M12 17.5h.01" />
    </>
  ),
  power: (
    <>
      <path d="M12 3v9" />
      <path d="M6.5 6.8a8 8 0 1 0 11 0" />
    </>
  ),
  spark: <path d="M12 2.5 14.2 9l6.5 2.2-6.5 2.2L12 20l-2.2-6.6L3.3 11.2 9.8 9 12 2.5Z" />,
  code: <path d="m8 6-5 6 5 6M16 6l5 6-5 6" />,
  folder: (
    <path d="M3 7.5A2.5 2.5 0 0 1 5.5 5h4.2l2 2h6.8A2.5 2.5 0 0 1 21 9.5v8A2.5 2.5 0 0 1 18.5 20h-13A2.5 2.5 0 0 1 3 17.5v-10Z" />
  ),
  file: (
    <>
      <path d="M6 3h7l5 5v13H6V3Z" />
      <path d="M13 3v5h5" />
    </>
  ),
  save: (
    <>
      <path d="M5 3h11l3 3v15H5V3Z" />
      <path d="M8 3v6h8V3M8 21v-7h8v7" />
    </>
  ),
  undo: (
    <>
      <path d="M9 7 4 12l5 5" />
      <path d="M4 12h9a6 6 0 0 1 0 12h-1" />
    </>
  ),
  close: <path d="m6 6 12 12M18 6 6 18" />,
  play: <path d="M7 4.5 19 12 7 19.5v-15Z" />,
  stop: <rect x="6" y="6" width="12" height="12" rx="1.5" />,
  history: (
    <>
      <path d="M3 12a9 9 0 1 0 3-6.7" />
      <path d="M3 4.5V10h5.5" />
      <path d="M12 7.5V12l3 2" />
    </>
  ),
  chevron: <path d="m9 6 6 6-6 6" />,
  down: <path d="M12 4.5v15M5.5 13l6.5 6.5 6.5-6.5" />,
  menu: <path d="M4 6.5h16M4 12h16M4 17.5h10" />,
} as const;

export type IconName = keyof typeof paths;

export function Icon({ name, className = "h-4 w-4" }: { name: IconName; className?: string }) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={1.7}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
      focusable="false"
    >
      {paths[name]}
    </svg>
  );
}

/* ------------------------------------------------------------------- layout */

export function PageHeader({
  title,
  description,
  actions,
  eyebrow,
}: {
  title: string;
  description?: ReactNode;
  actions?: ReactNode;
  eyebrow?: string;
}) {
  return (
    <header className="flex flex-wrap items-end justify-between gap-x-4 gap-y-3">
      <div className="min-w-0">
        {eyebrow && (
          <p className="mb-1 font-mono text-[10.5px] uppercase tracking-[0.18em] text-accent">
            {eyebrow}
          </p>
        )}
        <h1 className="text-[19px] font-semibold leading-tight tracking-tight text-fg">{title}</h1>
        {description && <p className="mt-1 max-w-2xl text-[13px] text-muted">{description}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </header>
  );
}

export function Card({
  title,
  subtitle,
  action,
  children,
  className = "",
  bodyClassName = "p-4",
}: {
  title?: ReactNode;
  subtitle?: ReactNode;
  action?: ReactNode;
  children: ReactNode;
  className?: string;
  bodyClassName?: string;
}) {
  return (
    <section className={`rounded-card border border-line bg-card ${className}`}>
      {(title || action) && (
        <header className="flex items-start justify-between gap-3 border-b border-line px-4 py-3">
          <div className="min-w-0">
            <h2 className="text-[13px] font-semibold text-fg">{title}</h2>
            {subtitle && <p className="mt-0.5 text-[11.5px] leading-snug text-muted">{subtitle}</p>}
          </div>
          {action}
        </header>
      )}
      <div className={bodyClassName}>{children}</div>
    </section>
  );
}

export function Stat({
  label,
  value,
  hint,
  tone = "default",
  icon,
}: {
  label: string;
  value: ReactNode;
  hint?: ReactNode;
  tone?: "default" | "good" | "warn" | "bad";
  icon?: IconName;
}) {
  const valueTone = {
    default: "text-fg",
    good: "text-accent",
    warn: "text-warn",
    bad: "text-danger",
  }[tone];

  const chip = {
    default: "border-line bg-raised text-muted",
    good: "border-accent/30 bg-accent/10 text-accent",
    warn: "border-warn/30 bg-warn/10 text-warn",
    bad: "border-danger/30 bg-danger/10 text-danger",
  }[tone];

  return (
    <div className="rounded-card border border-line bg-card p-4">
      <div className="flex items-start justify-between gap-2">
        <p className="text-[10.5px] font-semibold uppercase tracking-[0.13em] text-muted">{label}</p>
        {icon && (
          <span className={`grid h-6 w-6 place-items-center rounded-md border ${chip}`}>
            <Icon name={icon} className="h-3.5 w-3.5" />
          </span>
        )}
      </div>
      <p className={`mt-2.5 font-mono text-[24px] font-medium leading-none tracking-tight ${valueTone}`}>
        {value}
      </p>
      {hint && <p className="mt-2 truncate text-[11.5px] text-muted">{hint}</p>}
    </div>
  );
}

export function Badge({
  children,
  tone = "default",
  dot = false,
}: {
  children: ReactNode;
  tone?: "default" | "good" | "warn" | "bad";
  dot?: boolean;
}) {
  const tones = {
    default: "border-line bg-raised text-muted",
    good: "border-accent/35 bg-accent/10 text-accent",
    warn: "border-warn/35 bg-warn/10 text-warn",
    bad: "border-danger/35 bg-danger/10 text-danger",
  };

  return (
    <span
      className={`inline-flex items-center gap-1.5 rounded-md border px-2 py-[3px] text-[11px] font-medium leading-none ${tones[tone]}`}
    >
      {dot && (
        <span
          className={`h-1.5 w-1.5 rounded-full bg-current ${tone === "good" ? "pulse-dot" : ""}`}
          aria-hidden="true"
        />
      )}
      {children}
    </span>
  );
}

export function Spinner({ className = "h-3.5 w-3.5" }: { className?: string }) {
  return (
    <svg className={`animate-spin ${className}`} viewBox="0 0 24 24" fill="none" aria-hidden="true">
      <circle cx="12" cy="12" r="9" stroke="currentColor" strokeOpacity="0.25" strokeWidth="3" />
      <path d="M21 12a9 9 0 0 0-9-9" stroke="currentColor" strokeWidth="3" strokeLinecap="round" />
    </svg>
  );
}

export function Empty({ title, hint }: { title: string; hint?: string }) {
  return (
    <div className="rounded-lg border border-dashed border-line px-6 py-10 text-center">
      <p className="text-[13px] text-muted">{title}</p>
      {hint && <p className="mt-1 text-[11.5px] text-muted">{hint}</p>}
    </div>
  );
}

export function ErrorNote({ message }: { message: string | null }) {
  if (!message) return null;
  return (
    <p
      role="alert"
      className="flex items-start gap-2 rounded-lg border border-danger/35 bg-danger/10 px-3 py-2 text-[12px] text-danger"
    >
      <Icon name="warning" className="mt-px h-3.5 w-3.5 shrink-0" />
      <span className="min-w-0 break-words">{message}</span>
    </p>
  );
}

export function Notice({ message }: { message: string | null }) {
  if (!message) return null;
  return (
    <p
      role="status"
      className="flex items-start gap-2 rounded-lg border border-accent/30 bg-accent/[0.08] px-3 py-2 text-[12px] text-accent"
    >
      <Icon name="check" className="mt-px h-3.5 w-3.5 shrink-0" />
      <span className="min-w-0 break-words">{message}</span>
    </p>
  );
}

export function Field({
  label,
  hint,
  children,
}: {
  label: string;
  hint?: string;
  children: ReactNode;
}) {
  return (
    <label className="block">
      <span className="mb-1.5 block text-[11.5px] font-medium text-muted">{label}</span>
      {children}
      {hint && <span className="mt-1 block text-[11px] text-muted">{hint}</span>}
    </label>
  );
}

export function CodeBlock({ children, className = "" }: { children: ReactNode; className?: string }) {
  return (
    <pre
      className={`overflow-auto rounded-lg border border-line bg-shell p-3 font-mono text-[11.5px] leading-relaxed text-muted ${className}`}
    >
      {children}
    </pre>
  );
}

export function TableShell({ children }: { children: ReactNode }) {
  return <div className="overflow-x-auto">{children}</div>;
}
