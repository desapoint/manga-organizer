import { ChevronLeft, ChevronRight } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { ActionLink, Button, RangeSlider } from './ui';

export type ReadingDirection = 'rtl' | 'ltr';

export function ReaderPagination({ page, first, last, count, direction, onPage, onMove, children, continuation }: {
  page: number; first: number; last: number; count: number; direction: ReadingDirection;
  onPage: (page: number) => void; onMove: (step: number) => void; children: ReactNode;
  continuation?: { href: string; label: string };
}) {
  const dragging = useRef(false);
  const [preview, setPreview] = useState<number>();
  const [target, setTarget] = useState(String(page));
  const rtl = direction === 'rtl';
  const range = first === last ? `Page ${first} of ${count}` : `Pages ${first}–${last} of ${count}`;
  useEffect(() => setTarget(String(page)), [page]);

  const previous = <Button icon={rtl ? ChevronRight : ChevronLeft} variant="secondary" aria-label="Previous page"
    title="Previous page" disabled={first <= 1} onClick={() => onMove(-1)}>
    <span className="sr-only sm:not-sr-only">Previous page</span>
  </Button>;
  const next = continuation ? <ActionLink icon={rtl ? ChevronLeft : ChevronRight} href={continuation.href}
    aria-label={continuation.label} title={continuation.label}>
    <span className="sr-only sm:not-sr-only">{continuation.label}</span>
  </ActionLink> : <Button icon={rtl ? ChevronLeft : ChevronRight} variant="secondary" aria-label="Next page"
    title="Next page" disabled={last >= count} onClick={() => onMove(1)}>
    <span className="sr-only sm:not-sr-only">Next page</span>
  </Button>;

  return <nav aria-label={rtl ? 'Right-to-left reading controls' : 'Left-to-right reading controls'}
    className="grid shrink-0 grid-cols-[auto_minmax(0,1fr)_auto] items-center gap-x-2 border-t border-line bg-reader-panel px-3 py-2 sm:gap-x-4">
    {rtl ? next : previous}
    <RangeSlider aria-label="Reading page" aria-valuetext={preview === undefined ? range : `Page ${preview} of ${count}`}
      dir={direction} min={1} max={count} value={preview ?? page} disabled={count <= 1} className="w-full"
      onPointerDown={event => {
        event.currentTarget.setPointerCapture(event.pointerId);
        dragging.current = true;
      }}
      onChange={event => {
        const value = Number(event.currentTarget.value);
        if (dragging.current) setPreview(value);
        else onPage(value);
      }}
      onPointerUp={event => {
        if (!dragging.current) return;
        dragging.current = false;
        setPreview(undefined);
        onPage(Number(event.currentTarget.value));
      }}
      onLostPointerCapture={() => {
        dragging.current = false;
        setPreview(undefined);
      }} />
    {rtl ? previous : next}
    <div className="col-span-full flex flex-wrap items-center justify-center gap-2">
      <form className="flex items-center gap-2" onSubmit={event => {
        event.preventDefault();
        const value = Number(target);
        if (Number.isInteger(value) && value >= 1 && value <= count) onPage(value);
      }}>
        <label className="flex items-center gap-2 text-sm text-reader-muted">Page
          <input name="page" type="number" inputMode="numeric" min={1} max={count} step={1} required
            className="w-[5.25rem] tabular-nums" value={target} onChange={event => setTarget(event.currentTarget.value)} />
        </label>
        <span aria-hidden="true" className="text-sm text-reader-muted tabular-nums">of {count}</span>
        <Button type="submit" variant="secondary" aria-label="Go to page">Go</Button>
      </form>
      {first !== last && <span className="text-sm text-reader-muted tabular-nums">{range}</span>}
      {children}
    </div>
  </nav>;
}
