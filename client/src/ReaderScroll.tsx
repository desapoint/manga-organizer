import { useEffectEvent, useLayoutEffect, useRef, useState } from 'react';
import type { ReactNode, RefObject } from 'react';
import { ReaderFinishFrame } from './ReaderFinishTile';
import { initialReadingWidth } from './ReaderPreferences';
import type { ReaderSettings } from './ReaderPreferences';

export type ReaderPageSize = { width: number; height: number };
export type ScrollPosition = { page: number; offset: number };
export type ScrollTarget = ScrollPosition & { forward?: boolean; resume?: boolean };
type PageStatus = 'loading' | 'ready' | 'error';
type Axis = 'vertical' | 'ltr' | 'rtl';
type Point = { start: number; size: number };

function axisBounds(rect: DOMRect, axis: Axis): Point {
  if (axis === 'vertical') return { start: rect.top, size: rect.height };
  return { start: axis === 'rtl' ? -rect.right : rect.left, size: rect.width };
}

function viewportStart(port: HTMLElement, axis: Axis) {
  const rect = port.getBoundingClientRect();
  if (axis === 'vertical') return rect.top + port.clientTop;
  const left = rect.left + port.clientLeft;
  return axis === 'rtl' ? -left - port.clientWidth : left;
}

function scrollDistance(port: HTMLElement, axis: Axis) {
  if (axis === 'vertical') return port.scrollTop;
  return axis === 'rtl' ? port.scrollWidth - port.clientWidth - port.scrollLeft : port.scrollLeft;
}

function sizeTrack(track: HTMLDivElement, port: HTMLElement) {
  track.style.setProperty('--reader-width', `${port.clientWidth}px`);
  track.style.setProperty('--reader-height', `${port.clientHeight}px`);
}

function positionSlot(port: HTMLElement, slot: Element | null, axis: Axis, offset: number) {
  if (!slot) return;
  const { start, size } = axisBounds(slot.getBoundingClientRect(), axis);
  const delta = start + size * offset / 1000 - viewportStart(port, axis);
  if (axis === 'vertical') port.scrollTop += delta;
  else port.scrollLeft += axis === 'rtl' ? -delta : delta;
}

function visiblePosition(port: HTMLElement, strip: HTMLDivElement, axis: Axis, last: number): ScrollPosition {
  const start = viewportStart(port, axis);
  let low = 0;
  let high = last;
  while (low < high) {
    const middle = Math.floor((low + high) / 2);
    const box = axisBounds(strip.children[middle]!.getBoundingClientRect(), axis);
    if (box.start + box.size <= start + 0.5) low = middle + 1;
    else high = middle;
  }
  const box = axisBounds(strip.children[low]!.getBoundingClientRect(), axis);
  const offset = box.size > 0 ? Math.max(0, Math.min(1000, Math.round((start - box.start) * 1000 / box.size))) : 0;
  return { page: low, offset };
}

export function ReaderScroll({ canvas, pageUrl, pages, settings, zoom, target, onPosition, onRead, ending, onFinish, onLeaveEnding }: {
  canvas: RefObject<HTMLDivElement | null>;
  pageUrl: (page: number) => string; pages: ReaderPageSize[]; settings: ReaderSettings; zoom: number; target: ScrollTarget;
  onPosition: (position: ScrollPosition, status: PageStatus) => void; onRead: (position: ScrollPosition) => void;
  ending?: ReactNode; onFinish: (readable: boolean) => void; onLeaveEnding: () => void;
}) {
  const { mode, direction } = settings;
  const readingWidth = initialReadingWidth(settings);
  const axis: Axis = mode === 'vertical' ? 'vertical' : direction;
  const vertical = axis === 'vertical';
  const lastPage = pages.length - 1;
  const trackRef = useRef<HTMLDivElement>(null);
  const endSlot = useRef<HTMLDivElement>(null);
  const current = useRef<ScrollPosition>({ page: Math.min(target.page, lastPage), offset: target.offset });
  const activeTarget = useRef<ScrollTarget | null>(null);
  const readingPage = useRef<number | null>(target.resume || target.forward ? target.page : null);
  const awaitingPage = useRef<number | null>(null);
  const lastDistance = useRef(0);
  const pending = useRef<ScrollPosition | null>(null);
  const saveTimer = useRef<number>(undefined);
  const zoomFrame = useRef<number>(undefined);
  const previousZoom = useRef(zoom);
  const [nearby, setNearby] = useState(() => new Set([target.page]));
  const [unavailable, setUnavailable] = useState(() => new Set<number>());
  const [atBoundary, setAtBoundary] = useState(false);
  const reachedEnding = useRef(false);
  const reportPosition = useEffectEvent(onPosition);
  const reportRead = useEffectEvent(onRead);
  const reportFinish = useEffectEvent(onFinish);
  const reportLeave = useEffectEvent(onLeaveEnding);

  const flush = useEffectEvent(() => {
    window.clearTimeout(saveTimer.current);
    const position = pending.current;
    pending.current = null;
    if (position) reportRead(position);
  });

  const syncPosition = useEffectEvent((position: ScrollPosition, track: boolean) => {
    current.current = position;
    const image = canvas.current?.children.item(position.page)?.querySelector('img');
    const status = image?.complete ? image.naturalWidth ? 'ready' : 'error' : 'loading';
    reportPosition(position, status);
    if (!track || position.page === 0 || readingPage.current !== position.page) return;
    awaitingPage.current = status === 'loading' ? position.page : null;
    if (status !== 'ready') return;
    const queued = pending.current;
    if (!queued || position.page > queued.page || position.page === queued.page && position.offset > queued.offset) {
      pending.current = position;
    }
    window.clearTimeout(saveTimer.current);
    saveTimer.current = window.setTimeout(() => flush(), 180);
  });

  const synchronizeImage = useEffectEvent((event: Event) => {
    if (!(event.target instanceof HTMLImageElement)) return;
    const page = Number(event.target.dataset.page);
    setUnavailable(previous => {
      const failed = event.type === 'error';
      if (previous.has(page) === failed) return previous;
      const next = new Set(previous);
      if (failed) next.add(page);
      else next.delete(page);
      return next;
    });
    if (page === current.current.page) syncPosition(current.current, awaitingPage.current === page);
    if (page === lastPage && reachedEnding.current && event.type === 'load') {
      flush();
      reportFinish(true);
    }
  });

  useLayoutEffect(() => {
    const strip = canvas.current;
    const track = trackRef.current;
    const port = track?.parentElement;
    if (!port || !track || !strip) return;
    sizeTrack(track, port);
    const changed = activeTarget.current !== target;
    if (changed) {
      if (target.resume) pending.current = null;
      else flush();
      activeTarget.current = target;
      readingPage.current = target.resume || target.forward ? target.page : null;
      awaitingPage.current = null;
    }
    const position = changed ? target : reachedEnding.current ? { page: pages.length, offset: 0 } : current.current;
    const atEnd = position.page === pages.length;
    positionSlot(port, atEnd ? endSlot.current : strip.children.item(position.page), axis, position.offset);
    lastDistance.current = scrollDistance(port, axis);
    const page = Math.min(position.page, lastPage);
    if (changed || atEnd) {
      reachedEnding.current = atEnd;
      setAtBoundary(reachedEnding.current);
    }
    setNearby(previous => previous.has(page) ? previous : new Set([...previous, page]));
    syncPosition({ page, offset: position.offset }, target.forward === true && changed);
  }, [canvas, axis, readingWidth, target, lastPage, pages.length]);

  useLayoutEffect(() => {
    if (previousZoom.current === zoom) return;
    previousZoom.current = zoom;
    // The shared zoom handler anchors the viewport during layout. Update the reading indicator after that move.
    zoomFrame.current = requestAnimationFrame(() => {
      zoomFrame.current = undefined;
      const strip = canvas.current;
      const port = trackRef.current?.parentElement;
      if (!port || !strip) return;
      lastDistance.current = scrollDistance(port, axis);
      syncPosition(visiblePosition(port, strip, axis, lastPage), false);
    });
    return () => {
      cancelAnimationFrame(zoomFrame.current ?? 0);
      zoomFrame.current = undefined;
    };
  }, [canvas, axis, zoom, lastPage]);

  useLayoutEffect(() => {
    const strip = canvas.current;
    const track = trackRef.current;
    const port = track?.parentElement;
    if (!port || !track || !strip) return;
    const images = new IntersectionObserver(entries => {
      setNearby(previous => {
        const next = new Set(previous);
        for (const entry of entries) {
          const page = Number((entry.target as HTMLDivElement).dataset.page);
          if (entry.isIntersecting || current.current.page === page) next.add(page);
          else next.delete(page);
        }
        return next;
      });
    }, { root: port, rootMargin: '75%' });
    for (const slot of strip.querySelectorAll(':scope > [data-page]')) images.observe(slot);

    let viewportWidth = port.clientWidth;
    let viewportHeight = port.clientHeight;
    const resize = new ResizeObserver(() => {
      if (viewportWidth === port.clientWidth && viewportHeight === port.clientHeight) return;
      viewportWidth = port.clientWidth;
      viewportHeight = port.clientHeight;
      sizeTrack(track, port);
      const { page, offset } = current.current;
      if (reachedEnding.current) positionSlot(port, endSlot.current, axis, 0);
      else positionSlot(port, strip.children.item(page), axis, offset);
      lastDistance.current = scrollDistance(port, axis);
    });
    resize.observe(port);

    function scroll() {
      if (!port || !strip || zoomFrame.current !== undefined) return;
      if (viewportWidth !== port.clientWidth || viewportHeight !== port.clientHeight) return;
      const distance = scrollDistance(port, axis);
      if (distance === lastDistance.current) return;
      const forward = distance > lastDistance.current;
      lastDistance.current = distance;
      const position = visiblePosition(port, strip, axis, lastPage);
      const end = endSlot.current;
      const pastPages = end && axisBounds(end.getBoundingClientRect(), axis).start <= viewportStart(port, axis) + 2;
      const hadSeenLast = current.current.page === lastPage;
      if (position.page !== current.current.page) {
        if (pending.current) flush();
        awaitingPage.current = null;
        readingPage.current = forward && position.page === current.current.page + 1 ? position.page : null;
      }
      syncPosition(position, forward && (!pastPages || hadSeenLast));
      if (pastPages && forward && !reachedEnding.current) {
        reachedEnding.current = true;
        setAtBoundary(true);
        flush();
        const image = strip.children.item(lastPage)?.querySelector('img');
        reportFinish(Boolean(image?.complete && image.naturalWidth));
      } else if (!pastPages && reachedEnding.current && !forward) {
        reachedEnding.current = false;
        setAtBoundary(false);
        reportLeave();
      }
    }

    port.addEventListener('scroll', scroll, { passive: true });
    strip.addEventListener('load', synchronizeImage, true);
    strip.addEventListener('error', synchronizeImage, true);
    return () => {
      images.disconnect();
      resize.disconnect();
      port.removeEventListener('scroll', scroll);
      strip.removeEventListener('load', synchronizeImage, true);
      strip.removeEventListener('error', synchronizeImage, true);
      flush();
    };
  }, [canvas, axis, lastPage, pages.length]);

  const rowDirection = axis === 'rtl' ? 'flex-row-reverse' : '';
  return <div ref={trackRef} className={`flex w-max min-w-full ${vertical ? 'flex-col' : `min-h-full items-center ${rowDirection}`}`}>
    <div ref={canvas} className={`flex w-max shrink-0 ${vertical ? 'mx-auto flex-col' : `items-center ${rowDirection}`}`}>
      {pages.map(({ width, height }, page) => <div key={page} data-page={page} className="relative shrink-0" style={{
        aspectRatio: `${width} / ${height}`,
        ...(vertical ? { width: `calc(var(--reader-width, 100cqw) * ${readingWidth / 100} * ${zoom / 100})` } :
          { height: `calc(var(--reader-height, 100cqh) * ${zoom / 100})` }),
      }}>
        {nearby.has(page) && <img src={pageUrl(page)} data-page={page} alt={`Page ${page + 1} of ${pages.length}`}
          fetchPriority={page === target.page ? 'high' : 'auto'}
          draggable={false} decoding="async" className="absolute inset-0 size-full select-none object-contain"
          hidden={unavailable.has(page)} />}
        {unavailable.has(page) && nearby.has(page) && <p className="absolute inset-x-0 top-0 m-0 bg-sidebar p-3 text-center text-danger">
          Page {page + 1} could not be read.
        </p>}
      </div>)}
    </div>
    {/* The ending keeps a viewport-sized frame even when the page strip overflows across the reading axis. */}
    <div ref={endSlot} className={`shrink-0 ${vertical ? 'h-[var(--reader-height,100cqh)]' : 'w-[var(--reader-width,100cqw)] self-stretch'}`}>
      <ReaderFinishFrame className={vertical ? 'sticky left-0 h-full w-[var(--reader-width,100cqw)]'
        : 'sticky top-0 h-[var(--reader-height,100cqh)] w-full'}>
        {ending ?? (atBoundary && <p className="m-0 text-sm text-muted" role="status">
          {unavailable.has(lastPage) ? 'The final page could not be read.' : 'Loading final page…'}
        </p>)}
      </ReaderFinishFrame>
    </div>
  </div>;
}
