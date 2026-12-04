import { useEffectEvent, useLayoutEffect, useRef, useState } from 'react';
import type { ReactNode, RefObject } from 'react';
import { ReaderFinishFrame, ReaderLoadingCard } from './ReaderFinishTile';
import { initialReadingWidth } from './ReaderPreferences';
import type { ReaderSettings } from './ReaderPreferences';

export type ReaderPageSize = { width: number; height: number };
export type ScrollPosition = { page: number; offset: number };
export type ScrollTarget = ScrollPosition & { release?: string; forward?: boolean; resume?: boolean };
export type ScrollRelease = { id: string; pages: ReaderPageSize[]; pageUrl: (page: number) => string;
  ending?: ReactNode; followed?: boolean };
type Slot = { release: ScrollRelease; page: number; size?: ReaderPageSize };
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

export function ReaderScroll({ canvas, releases, settings, zoom, target, onPosition, onRead, onFinish, onApproach }: {
  canvas: RefObject<HTMLDivElement | null>; releases: ScrollRelease[]; settings: ReaderSettings;
  zoom: number; target: ScrollTarget;
  onPosition: (id: string, position: ScrollPosition, status: PageStatus, boundary: boolean) => void;
  onRead: (id: string, position: ScrollPosition) => void;
  onFinish: (id: string) => void;
  onApproach: (id: string) => void;
}) {
  const { mode, direction } = settings;
  const readingWidth = initialReadingWidth(settings);
  const axis: Axis = mode === 'vertical' ? 'vertical' : direction;
  const vertical = axis === 'vertical';
  const slots = releases.flatMap(release => [
    ...release.pages.map((size, page): Slot => ({ release, page, size })),
    { release, page: release.pages.length } as Slot,
  ]);
  const lastSlot = slots.length - 1;
  const findTarget = () => Math.max(0, slots.findIndex(slot =>
    slot.release.id === (target.release ?? releases[0]?.id) && slot.page === target.page));
  const trackRef = useRef<HTMLDivElement>(null);
  const current = useRef<ScrollPosition>({ page: findTarget(), offset: target.offset });
  const activeTarget = useRef<ScrollTarget | null>(null);
  const readingPage = useRef<number | null>(null);
  const awaitingPage = useRef<number | null>(null);
  const lastDistance = useRef(0);
  const pending = useRef<ScrollPosition | null>(null);
  const saveTimer = useRef<number>(undefined);
  const zoomFrame = useRef<number>(undefined);
  const previousZoom = useRef(zoom);
  const previousWidth = useRef(readingWidth);
  const previousLastSlot = useRef(lastSlot);
  const previousAxis = useRef(axis);
  const boundaryFrom = useRef<number | null>(null);
  const [nearby, setNearby] = useState(() => new Set([current.current.page]));
  const [unavailable, setUnavailable] = useState(() => new Set<number>());
  const reportPosition = useEffectEvent(onPosition);
  const reportRead = useEffectEvent(onRead);
  const reportFinish = useEffectEvent(onFinish);
  const reportApproach = useEffectEvent(onApproach);

  const flush = useEffectEvent(() => {
    window.clearTimeout(saveTimer.current);
    const position = pending.current;
    pending.current = null;
    if (position && slots[position.page]) {
      const { release, page } = slots[position.page]!;
      reportRead(release.id, { page, offset: position.offset });
    }
  });

  const statusAt = (slot: number): PageStatus => {
    const image = canvas.current?.children.item(slot)?.querySelector('img');
    return image?.complete ? image.naturalWidth ? 'ready' : 'error' : 'loading';
  };

  const syncPosition = useEffectEvent((position: ScrollPosition, track: boolean) => {
    current.current = position;
    const { release, page, size } = slots[position.page]!;
    const strip = canvas.current;
    if (strip) strip.dataset.currentSlot = String(position.page);
    const status = statusAt(size ? position.page : position.page - 1);
    reportPosition(release.id, { page: size ? page : page - 1, offset: position.offset }, status, !size);
    if (!size || page === 0 || !track || readingPage.current !== position.page) return;
    awaitingPage.current = status === 'loading' ? position.page : null;
    if (status !== 'ready') return;
    const queued = pending.current;
    if (!queued || position.page > queued.page || position.page === queued.page && position.offset > queued.offset) {
      pending.current = position;
    }
    window.clearTimeout(saveTimer.current);
    saveTimer.current = window.setTimeout(() => flush(), 180);
  });

  const reachBoundary = useEffectEvent((index: number) => {
    if (statusAt(index - 1) !== 'ready') {
      boundaryFrom.current = index;
      return;
    }
    boundaryFrom.current = null;
    flush();
    reportFinish(slots[index]!.release.id);
  });

  const synchronizeImage = useEffectEvent((event: Event) => {
    if (!(event.target instanceof HTMLImageElement)) return;
    const index = Number(event.target.dataset.slot);
    setUnavailable(previous => {
      const failed = event.type === 'error';
      if (previous.has(index) === failed) return previous;
      const next = new Set(previous);
      if (failed) next.add(index);
      else next.delete(index);
      return next;
    });
    const visible = current.current.page;
    if (index === visible || !slots[visible]?.size && index === visible - 1) {
      syncPosition(current.current, awaitingPage.current === index);
    }
    if (boundaryFrom.current === index + 1 && visible === index + 1 && event.type === 'load') {
      reachBoundary(index + 1);
    }
  });

  const positionTrack = useEffectEvent((port: HTMLElement, strip: HTMLDivElement) => {
    const changed = activeTarget.current !== target;
    const resized = previousWidth.current !== readingWidth || previousAxis.current !== axis;
    const movedByAppend = previousLastSlot.current !== lastSlot && axis === 'rtl';
    previousWidth.current = readingWidth;
    previousAxis.current = axis;
    previousLastSlot.current = lastSlot;
    if (!changed && !resized && !movedByAppend) return;

    const index = changed ? findTarget() : current.current.page;
    const offset = changed ? target.offset : current.current.offset;
    if (changed) {
      if (target.resume) pending.current = null;
      else flush();
      activeTarget.current = target;
      readingPage.current = target.resume || target.forward ? index : null;
      awaitingPage.current = null;
      boundaryFrom.current = null;
    }
    positionSlot(port, strip.children.item(index), axis, offset);
    lastDistance.current = scrollDistance(port, axis);
    const actual = visiblePosition(port, strip, axis, lastSlot);
    setNearby(previous => previous.has(index) ? previous : new Set([...previous, index, Math.max(index - 1, 0)]));
    syncPosition({ page: index, offset: actual.page === index ? actual.offset : offset }, target.forward === true && changed);
    if (changed && target.forward && !slots[index]!.size) reachBoundary(index);
  });

  useLayoutEffect(() => {
    const strip = canvas.current;
    const track = trackRef.current;
    const port = track?.parentElement;
    if (!port || !track || !strip) return;
    sizeTrack(track, port);
    positionTrack(port, strip);
  }, [canvas, axis, readingWidth, target, lastSlot]);

  useLayoutEffect(() => {
    if (previousZoom.current === zoom) return;
    previousZoom.current = zoom;
    zoomFrame.current = requestAnimationFrame(() => {
      zoomFrame.current = undefined;
      const strip = canvas.current;
      const port = trackRef.current?.parentElement;
      if (!port || !strip) return;
      lastDistance.current = scrollDistance(port, axis);
      syncPosition(visiblePosition(port, strip, axis, lastSlot), false);
    });
    return () => {
      cancelAnimationFrame(zoomFrame.current ?? 0);
      zoomFrame.current = undefined;
    };
  }, [canvas, axis, zoom, lastSlot]);

  const handleApproach = useEffectEvent((entries: IntersectionObserverEntry[]) => {
    setNearby(previous => {
      const next = new Set(previous);
      for (const entry of entries) {
        const index = Number((entry.target as HTMLElement).dataset.slot);
        if (entry.isIntersecting || current.current.page === index) next.add(index);
        else next.delete(index);
      }
      return next;
    });
    for (const entry of entries) {
      const index = Number((entry.target as HTMLElement).dataset.slot);
      if (entry.isIntersecting && slots[index] && !slots[index]!.size) reportApproach(slots[index]!.release.id);
    }
  });

  const trackScroll = useEffectEvent((port: HTMLElement, strip: HTMLDivElement) => {
    if (zoomFrame.current !== undefined) return;
    const distance = scrollDistance(port, axis);
    if (distance === lastDistance.current) return;
    const forward = distance > lastDistance.current;
    lastDistance.current = distance;
    const previous = current.current.page;
    const position = visiblePosition(port, strip, axis, lastSlot);
    if (position.page !== previous) {
      flush();
      awaitingPage.current = null;
      boundaryFrom.current = null;
      readingPage.current = forward && position.page === previous + 1 ? position.page : null;
      if (forward && position.page > previous && slots[previous]!.size && !slots[previous + 1]?.size) {
        reachBoundary(previous + 1);
      }
    }
    syncPosition(position, forward);
  });

  useLayoutEffect(() => {
    const strip = canvas.current;
    const track = trackRef.current;
    const port = track?.parentElement;
    if (!port || !track || !strip) return;
    const images = new IntersectionObserver(handleApproach, { root: port, rootMargin: '75%' });
    for (const slot of strip.children) images.observe(slot);

    let viewportWidth = port.clientWidth;
    let viewportHeight = port.clientHeight;
    const resize = new ResizeObserver(() => {
      if (viewportWidth === port.clientWidth && viewportHeight === port.clientHeight) return;
      viewportWidth = port.clientWidth;
      viewportHeight = port.clientHeight;
      sizeTrack(track, port);
      const { page, offset } = current.current;
      positionSlot(port, strip.children.item(page), axis, offset);
      lastDistance.current = scrollDistance(port, axis);
    });
    resize.observe(port);

    function scroll() {
      if (!port || !strip || viewportWidth !== port.clientWidth || viewportHeight !== port.clientHeight) return;
      trackScroll(port, strip);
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
  }, [canvas, axis, lastSlot]);

  const rowDirection = axis === 'rtl' ? 'flex-row-reverse' : '';
  return <div ref={trackRef} className="w-max min-h-full min-w-full">
    <div ref={canvas} className={`flex w-max min-h-full min-w-full ${vertical ? 'flex-col items-center' : `items-center ${rowDirection}`}`}>
      {slots.map(({ release, page, size }, index) => size
        ? <div key={`${release.id}:${page}`} data-slot={index} data-page={page} data-release={release.id} className="relative shrink-0" style={{
          aspectRatio: `${size.width} / ${size.height}`,
          ...(vertical ? { width: `calc(var(--reader-width, 100cqw) * ${readingWidth / 100} * ${zoom / 100})` }
            : { height: `calc(var(--reader-height, 100cqh) * ${zoom / 100})` }),
        }}>
          {nearby.has(index) && <img src={release.pageUrl(page)} data-slot={index} alt={`Page ${page + 1} of ${release.pages.length}`}
            fetchPriority={index === current.current.page ? 'high' : 'auto'}
            draggable={false} decoding="async" className="absolute inset-0 size-full select-none object-contain"
            hidden={unavailable.has(index)} />}
          {unavailable.has(index) && nearby.has(index) && <p className="absolute inset-x-0 top-0 m-0 bg-sidebar p-3 text-center text-danger">
            Page {page + 1} could not be read.
          </p>}
        </div>
        : <div key={`${release.id}:end`} data-slot={index} className={`grid shrink-0 self-stretch ${vertical
          ? release.followed ? 'min-h-[max(17rem,45cqh)]' : 'min-h-[var(--reader-height,100cqh)]'
          : release.followed ? 'w-[min(100cqw,max(20rem,52cqw))]' : 'w-[var(--reader-width,100cqw)]'}`}>
          <ReaderFinishFrame className={vertical ? 'sticky left-0 h-full w-[var(--reader-width,100cqw)]'
            : 'sticky top-0 h-[var(--reader-height,100cqh)] w-full'}>
            {release.ending ?? (unavailable.has(index - 1)
              ? <p className="m-0 text-sm text-danger" role="alert">The final page could not be read.</p>
              : <ReaderLoadingCard>Loading final page…</ReaderLoadingCard>)}
          </ReaderFinishFrame>
        </div>)}
    </div>
  </div>;
}
