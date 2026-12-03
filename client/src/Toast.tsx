import { Check, CircleAlert, Info, X } from 'lucide-react';
import { createContext, useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react';
import type { MouseEvent, ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { WebLink } from './navigation';

type Kind = 'success' | 'info' | 'error';
type ToastAction = { href: string; label: string };
type Notice = { id: number; kind: Kind; message: string; action?: ToastAction | ToastAction[] };
type Issue = Pick<Notice, 'kind' | 'message'> & { visible: boolean };
type IssueNotice = Issue & { id: number; key: string; dismissed: boolean };
type Notify = (kind: Kind, message: string, action?: Notice['action']) => void;
type ReportIssue = (key: string, issue: Issue | null | undefined) => void;
const ToastContext = createContext<{ notify: Notify; reportIssue: ReportIssue; attach: (element: HTMLElement) => () => void } | null>(null);
const dismissalPrefix = 'manga-organizer:dismissed-issue:';

function restoredDismissal(key: string) {
  try { return sessionStorage.getItem(dismissalPrefix + key) === 'true'; }
  catch { return false; }
}

function rememberDismissal(key: string, dismissed: boolean) {
  try {
    if (dismissed) sessionStorage.setItem(dismissalPrefix + key, 'true');
    else sessionStorage.removeItem(dismissalPrefix + key);
  } catch { /* The current page can still remember the dismissal. */ }
}

export function useToast(): Notify {
  return useContext(ToastContext)!.notify;
}

// A null message resolves the issue. An unknown message or unmounted producer pauses it.
export function usePersistentToast(key: string, kind: Kind, message: string | null | undefined, visible = true) {
  const { reportIssue } = useContext(ToastContext)!;
  useEffect(() => {
    reportIssue(key, typeof message === 'string' ? { kind, message, visible } : message);
  }, [key, kind, message, reportIssue, visible]);
  useEffect(() => () => reportIssue(key, undefined), [key, reportIssue]);
}

export function ToastAnchor() {
  const target = useRef<HTMLDivElement>(null);
  const attach = useContext(ToastContext)?.attach;
  useLayoutEffect(() => {
    if (target.current) return attach?.(target.current);
  }, [attach]);
  return <div ref={target} />;
}

function ToastItem({ notice, dismiss, issueKey }: { notice: Notice; dismiss: (id: number, issueKey?: string) => void; issueKey?: string }) {
  const { id, kind, message, action } = notice;
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const actionCount = Array.isArray(action) ? action.length : Number(Boolean(action));
  const duration = actionCount > 1 ? 10000 : actionCount === 1 ? 8000 : kind === 'error' ? 5000 : kind === 'info' ? 4000 : 3000;
  const remaining = useRef(duration);
  useEffect(() => {
    if (issueKey !== undefined || hovered || focused) return;
    const deadline = performance.now() + remaining.current;
    const timer = window.setTimeout(() => dismiss(id), remaining.current);
    return () => {
      window.clearTimeout(timer);
      remaining.current = Math.max(0, deadline - performance.now());
    };
  }, [dismiss, focused, hovered, id, issueKey]);
  const style = { success: [Check, 'text-positive'], info: [Info, 'text-accent-readable'], error: [CircleAlert, 'text-danger'] } as const;
  const [Icon, color] = style[kind];
  const icon = <Icon aria-hidden="true" className={`size-4 shrink-0 ${color}`} />;
  const status = kind === 'error' ? 'alert' : 'status';
  const single = action && !Array.isArray(action) ? action : null;

  function follow(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    if (single) dismiss(id, issueKey);
  }

  return <li onMouseEnter={() => setHovered(true)} onMouseLeave={() => setHovered(false)}
    onFocus={() => setFocused(true)}
    onBlur={event => { if (!event.currentTarget.contains(event.relatedTarget)) setFocused(false); }}
    className="pointer-events-auto flex items-center rounded-xl border border-control bg-elevated text-ink shadow-lg">
    {single ? <WebLink href={single.href} onClick={follow} aria-label={`${message} ${single.label}`}
      className="flex min-w-0 flex-1 items-center gap-3 rounded-lg p-3 text-ink no-underline hover:bg-nav-hover">
      {icon}
      <span className="min-w-0 text-sm wrap-anywhere">
        <span role={status} className="block">{message}</span>
        <span className="font-semibold text-accent-readable underline underline-offset-3">{single.label}</span>
      </span>
    </WebLink> : <div className="flex min-w-0 flex-1 items-start gap-3 p-3">
      {icon}
      <div className="min-w-0 flex-1 text-sm wrap-anywhere">
        <p role={status} className="m-0">{message}</p>
        {Array.isArray(action) && <ul aria-label="Open linked series" role="list"
          className="m-0 mt-2 grid max-h-[min(40dvh,12rem)] list-none gap-1 overflow-auto p-0">
          {action.map(({ href, label }) => <li key={href}>
            <WebLink href={href} className="block rounded px-1 py-1.5 text-accent-readable underline underline-offset-3 hover:bg-nav-hover">{label}</WebLink>
          </li>)}
        </ul>}
      </div>
    </div>}
    <button type="button" aria-label="Dismiss notification" title="Dismiss notification"
      className="me-3 grid size-8 shrink-0 cursor-pointer place-items-center rounded-md border-0 bg-transparent text-muted hover:bg-nav-hover hover:text-ink"
      onClick={() => dismiss(id, issueKey)}><X className="size-4" aria-hidden="true" /></button>
  </li>;
}

export function ToastProvider({ children }: { children: ReactNode }) {
  const [notices, setNotices] = useState<Notice[]>([]);
  const [issues, setIssues] = useState<IssueNotice[]>([]);
  const [anchors, setAnchors] = useState<HTMLElement[]>([]);
  const nextId = useRef(0);
  const notify = useCallback<Notify>((kind, message, action) => {
    const id = ++nextId.current;
    setNotices(current => !action && current.some(notice => !notice.action && notice.kind === kind && notice.message === message)
      ? current : [...current.slice(-3), { id, kind, message, action }]);
  }, []);
  const reportIssue = useCallback<ReportIssue>((key, issue) => {
    const id = ++nextId.current;
    if (issue === null) rememberDismissal(key, false);
    const dismissed = !!issue && restoredDismissal(key);
    setIssues(current => {
      const previous = current.find(entry => entry.key === key);
      if (issue === null) return previous ? current.filter(entry => entry.key !== key) : current;
      if (issue === undefined) return previous?.visible
        ? current.map(entry => entry === previous ? { ...entry, visible: false } : entry) : current;
      if (!previous) return [...current, { ...issue, key, id, dismissed }];
      if (previous.kind === issue.kind && previous.message === issue.message && previous.visible === issue.visible) return current;
      return current.map(entry => entry === previous ? { ...entry, ...issue } : entry);
    });
  }, []);
  const dismiss = useCallback((id: number, issueKey?: string) => {
    if (issueKey === undefined) {
      setNotices(current => current.filter(notice => notice.id !== id));
    } else {
      rememberDismissal(issueKey, true);
      setIssues(current => current.map(issue => issue.id === id ? { ...issue, dismissed: true } : issue));
    }
  }, []);
  const attach = useCallback((element: HTMLElement) => {
    setAnchors(current => [...current, element]);
    return () => setAnchors(current => current.filter(anchor => anchor !== element));
  }, []);
  const visible = [...notices, ...issues.filter(issue => issue.visible && !issue.dismissed)].sort((a, b) => a.id - b.id);
  return <ToastContext.Provider value={{ notify, reportIssue, attach }}>
    {children}
    {visible.length > 0 && createPortal(
      <ul aria-label="Notifications" role="list" className="pointer-events-none fixed right-4 bottom-[calc(1rem+env(safe-area-inset-bottom))]
        z-50 m-0 grid w-[min(24rem,calc(100%-2rem))] list-none gap-2 p-0 max-[50rem]:bottom-[calc(5.5rem+env(safe-area-inset-bottom))]">
        {visible.map(notice => <ToastItem key={notice.id} notice={notice} dismiss={dismiss} issueKey={'key' in notice ? notice.key : undefined} />)}
      </ul>, anchors.at(-1) ?? document.body)}
  </ToastContext.Provider>;
}
