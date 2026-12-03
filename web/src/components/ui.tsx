import type { ButtonHTMLAttributes, ReactNode } from 'react';
import { cx } from '../lib/cx';


type Tone = 'neutral' | 'cyan' | 'emerald' | 'amber' | 'rose' | 'violet' | 'sky';

const TONES: Record<Tone, string> = {
  neutral: 'border-slate-600/60 bg-slate-700/30 text-slate-300',
  cyan: 'border-cyan-500/40 bg-cyan-500/10 text-cyan-300',
  emerald: 'border-emerald-500/40 bg-emerald-500/10 text-emerald-300',
  amber: 'border-amber-500/40 bg-amber-500/10 text-amber-300',
  rose: 'border-rose-500/40 bg-rose-500/10 text-rose-300',
  violet: 'border-violet-500/40 bg-violet-500/10 text-violet-300',
  sky: 'border-sky-500/40 bg-sky-500/10 text-sky-300',
};

export function Badge({ tone = 'neutral', children, title }: { tone?: Tone | undefined; children: ReactNode; title?: string | undefined }) {
  return (
    <span
      title={title}
      className={cx('inline-flex items-center gap-1 whitespace-nowrap rounded-md border px-1.5 py-0.5 text-[11px] font-medium', TONES[tone])}
    >
      {children}
    </span>
  );
}

type Variant = 'primary' | 'secondary' | 'ghost' | 'danger';

const VARIANTS: Record<Variant, string> = {
  primary: 'bg-cyan-500 text-slate-950 hover:bg-cyan-400 disabled:bg-cyan-500/40',
  secondary: 'border border-surface-600 bg-surface-800 text-slate-200 hover:border-slate-500 hover:bg-surface-700',
  ghost: 'text-slate-400 hover:bg-surface-800 hover:text-slate-200',
  danger: 'border border-rose-500/40 bg-rose-500/10 text-rose-300 hover:bg-rose-500/20',
};

export function Button({
  variant = 'secondary',
  className,
  children,
  ...props
}: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant }) {
  return (
    <button
      type="button"
      className={cx(
        'inline-flex items-center justify-center gap-1.5 rounded-lg px-3 py-1.5 text-sm font-medium transition-colors focus:outline-none focus-visible:ring-2 focus-visible:ring-cyan-400/60 disabled:cursor-not-allowed disabled:opacity-60',
        VARIANTS[variant],
        className,
      )}
      {...props}
    >
      {children}
    </button>
  );
}

export function Panel({
  title,
  icon,
  actions,
  children,
  className,
}: {
  title: ReactNode;
  icon?: ReactNode | undefined;
  actions?: ReactNode | undefined;
  children: ReactNode;
  className?: string | undefined;
}) {
  return (
    <section className={cx('flex min-w-0 flex-col rounded-xl border border-surface-700 bg-surface-900/80', className)}>
      <header className="flex items-center justify-between gap-3 border-b border-surface-700 px-4 py-2.5">
        <h2 className="flex items-center gap-2 text-sm font-semibold text-slate-200">
          {icon}
          {title}
        </h2>
        {actions && <div className="flex items-center gap-2">{actions}</div>}
      </header>
      <div className="min-h-0 flex-1">{children}</div>
    </section>
  );
}

export function EmptyState({ icon, title, children }: { icon: ReactNode; title: string; children?: ReactNode }) {
  return (
    <div className="flex h-full min-h-[160px] flex-col items-center justify-center gap-2 px-6 py-8 text-center">
      <div className="text-slate-600">{icon}</div>
      <p className="text-sm font-medium text-slate-400">{title}</p>
      {children && <p className="max-w-md text-xs text-slate-500">{children}</p>}
    </div>
  );
}

export function ErrorNote({ message }: { message: string }) {
  return (
    <div role="alert" className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 text-xs text-rose-200">
      {message}
    </div>
  );
}

export function SqlBlock({ sql, className }: { sql: string; className?: string | undefined }) {
  return (
    <pre
      className={cx(
        'overflow-x-auto whitespace-pre-wrap break-words rounded-lg border border-surface-700 bg-surface-950 p-3 font-mono text-[12px] leading-relaxed text-slate-300',
        className,
      )}
    >
      {sql}
    </pre>
  );
}
