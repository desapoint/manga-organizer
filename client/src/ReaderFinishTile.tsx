import { ArrowLeft, ArrowRight, BookOpen, Check, Flag, TriangleAlert } from 'lucide-react';
import type { ReactNode } from 'react';
import { Button } from './ui';

type Continuation = { contentId: string; fileId: string; rootId: string; seriesKey: string;
  volume: string | null; chapter: string | null; volumeArchive: boolean };
type Range = { first: number; last: number };
export type ReaderEnding = { next: Continuation | null; gap: boolean;
  missingChapters: Range[]; missingVolumes: Range[]; coverageUnknown: boolean };

export function ReaderFinishFrame({ children, className }: { children: ReactNode; className: string }) {
  return <div data-reader-finish-frame className={`grid items-center-safe justify-items-center overflow-y-auto p-4 ${className}`}>
    {children}
  </div>;
}

function missingLabel(ranges: Range[], unit: string) {
  if (!ranges.length) return null;
  const plural = ranges.length > 1 || ranges[0]!.first !== ranges[0]!.last;
  const labels = ranges.slice(0, 5).map(({ first, last }) => first === last ? String(first) : `${first}–${last}`);
  if (ranges.length > labels.length) labels.push(`and ${ranges.length - labels.length} more ranges`);
  return `${unit}${plural ? 's' : ''} ${labels.join(', ')}`;
}

export function ReaderFinishTile({ ending, failed, kind, tracked, completed, blocked, rtl, onNext, onMark, onRetry }: {
  ending: ReaderEnding | null; failed: boolean; kind: string; tracked: boolean; completed: boolean;
  blocked: boolean; rtl: boolean; onNext: () => void; onMark: () => void; onRetry: () => void;
}) {
  const missing = ending && [missingLabel(ending.missingChapters, 'Chapter'), missingLabel(ending.missingVolumes, 'Volume')].filter(Boolean).join(' · ');
  const next = ending?.next;
  const nextKind = next?.volumeArchive ? 'volume' : 'chapter';
  const nextNumber = next?.volumeArchive ? next.volume : next?.chapter;
  const nextLabel = ending?.gap ? `Skip to ${nextKind}${nextNumber ? ' ' + nextNumber : ''}` : `Next ${nextKind}`;
  const atLocalEnd = ending && !next;
  const hasWarning = ending?.gap || Boolean(missing);
  const Icon = hasWarning ? TriangleAlert : atLocalEnd ? Flag : completed ? Check : BookOpen;
  const title = atLocalEnd ? 'End of local files' : ending?.gap ? 'Gap before the next file'
    : completed ? `${kind} finished` : `End of ${kind.toLowerCase()}`;

  return <section tabIndex={-1} aria-label="End of release"
    className="surface grid w-full max-w-md min-w-0 justify-items-center gap-3 rounded-xl p-5 text-center sm:p-7">
    <Icon className={hasWarning ? 'size-6 text-warning' : 'size-6 text-accent-readable'} aria-hidden="true" />
    <h2 className="m-0 text-xl font-semibold">{title}</h2>
    {completed && (atLocalEnd || ending?.gap) && <p className="m-0 text-sm text-muted">{kind} finished.</p>}
    {missing && <p className="m-0 text-sm text-warning">Missing locally · {missing}</p>}
    {ending?.coverageUnknown && <p className="m-0 text-sm text-muted">Release coverage is unknown.</p>}
    {ending?.gap && !missing && <p className="m-0 text-sm text-muted">The next local file is outside the verified reading sequence.</p>}
    {atLocalEnd && !missing && !ending.coverageUnknown && <p className="m-0 text-sm text-muted">You’ve reached the last local release.</p>}
    {!ending && <p className="m-0 text-sm text-muted" role={failed ? 'alert' : 'status'}>
      {failed ? 'Could not check the next release.' : 'Checking for the next release…'}
    </p>}
    <div className="flex flex-wrap items-center justify-center gap-2">
      {tracked && !completed && <Button variant={next ? 'secondary' : 'primary'} icon={Check} onClick={onMark} disabled={blocked}>Mark as read</Button>}
      {next && <Button icon={rtl ? ArrowLeft : ArrowRight} onClick={onNext} disabled={blocked}>{nextLabel}</Button>}
      {failed && <Button variant="secondary" onClick={onRetry}>Retry</Button>}
    </div>
  </section>;
}
