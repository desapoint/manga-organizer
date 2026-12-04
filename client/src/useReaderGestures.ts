import { useCallback, useLayoutEffect, useRef, useState } from 'react';
import type { PointerEvent } from 'react';

type Point = { x: number; y: number };
type AxisAnchor = { fraction: number; offset: number | null };

function axisAnchor(pointer: number | undefined, viewportStart: number, viewportSize: number,
  imageStart: number, imageSize: number, overflows: boolean): AxisAnchor {
  if (!overflows) return { fraction: 0.5, offset: null };
  const position = pointer ?? viewportStart + viewportSize / 2;
  return {
    fraction: Math.max(0, Math.min(1, (position - imageStart) / imageSize)),
    offset: pointer === undefined ? null : Math.max(0, Math.min(viewportSize, position - viewportStart)),
  };
}

export function useReaderGestures(view: string | null, horizontalScroll: boolean, rtl: boolean, zoomEnabled: boolean, continuous = false) {
  const viewport = useRef<HTMLDivElement>(null);
  const canvas = useRef<HTMLDivElement>(null);
  const [zoom, setZoom] = useState(100);
  const requestedZoom = useRef(100);
  const zoomAllowed = useRef(zoomEnabled);
  const anchor = useRef<{ viewport: HTMLDivElement; image: HTMLElement; x: AxisAnchor; y: AxisAnchor } | null>(null);
  const drag = useRef<{ id: number; x: number; y: number; left: number; top: number } | null>(null);
  const suppressClick = useRef(false);

  useLayoutEffect(() => {
    zoomAllowed.current = zoomEnabled;
  }, [zoomEnabled]);

  const resetZoom = useCallback((value: number) => {
    anchor.current = null;
    requestedZoom.current = value;
    setZoom(value);
  }, []);

  const changeZoom = useCallback((value: number, point?: Point) => {
    if (!zoomAllowed.current) return;
    const next = Math.max(50, Math.min(300, value));
    if (Number.isNaN(next) || next === requestedZoom.current) return;
    requestedZoom.current = next;

    const port = viewport.current;
    const strip = canvas.current;
    const pointedPage = continuous && point ? document.elementFromPoint(point.x, point.y)?.closest<HTMLElement>('[data-release]') : null;
    const image = strip && continuous ? pointedPage ?? strip.children.item(Number(strip.dataset.currentSlot)) as HTMLElement | null : strip;
    const bounds = image?.getBoundingClientRect();
    if (port && image && bounds?.width && bounds.height) {
      const { left, top } = port.getBoundingClientRect();
      anchor.current = {
        viewport: port,
        image,
        x: axisAnchor(point?.x, left + port.clientLeft, port.clientWidth, bounds.left, bounds.width, port.scrollWidth > port.clientWidth),
        y: axisAnchor(point?.y, top + port.clientTop, port.clientHeight, bounds.top, bounds.height, port.scrollHeight > port.clientHeight),
      };
    } else {
      anchor.current = null;
    }
    setZoom(next);
  }, [continuous]);

  useLayoutEffect(() => {
    const saved = anchor.current;
    anchor.current = null;
    const port = viewport.current;
    if (!saved || !port || saved.viewport !== port || !saved.image.isConnected) return;
    const bounds = saved.image.getBoundingClientRect();
    const { left, top } = port.getBoundingClientRect();
    // The scrollport clamps these offsets to the reachable part of the image.
    const x = Math.min(saved.x.offset ?? port.clientWidth / 2, port.clientWidth);
    const y = Math.min(saved.y.offset ?? port.clientHeight / 2, port.clientHeight);
    port.scrollLeft += bounds.left + saved.x.fraction * bounds.width - left - port.clientLeft - x;
    port.scrollTop += bounds.top + saved.y.fraction * bounds.height - top - port.clientTop - y;
  }, [zoom]);

  useLayoutEffect(() => {
    const port = viewport.current;
    if (view === null || !port) return;
    let frame = 0;
    let change = 0;
    let point: Point;
    let pinchDistance: number | null = null;

    function queueZoom(amount: number, at: Point) {
      change += amount;
      point = at;
      if (frame) return;
      frame = requestAnimationFrame(() => {
        changeZoom(requestedZoom.current * Math.exp(change), point);
        change = 0;
        frame = 0;
      });
    }

    function wheel(event: WheelEvent) {
      if (!event.deltaY) return;
      const unit = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? port!.clientHeight : 1;
      if (event.ctrlKey) {
        event.preventDefault();
        if (zoomAllowed.current) queueZoom(-event.deltaY * unit * 0.002, { x: event.clientX, y: event.clientY });
      } else if (horizontalScroll && !event.deltaX && !event.shiftKey && port!.scrollHeight <= port!.clientHeight) {
        const finish = event.target instanceof Element ? event.target.closest<HTMLElement>('[data-reader-finish-frame]') : null;
        if (finish && (event.deltaY < 0 ? finish.scrollTop > 0 : finish.scrollTop + finish.clientHeight < finish.scrollHeight)) return;
        event.preventDefault();
        port!.scrollLeft += (rtl ? -1 : 1) * event.deltaY * unit;
      }
    }

    function pinch(event: TouchEvent) {
      if (event.touches.length < 2) {
        pinchDistance = null;
        return;
      }
      const first = event.touches[0]!;
      const second = event.touches[1]!;
      if (event.cancelable) event.preventDefault();
      suppressClick.current = true;
      const distance = Math.hypot(first.clientX - second.clientX, first.clientY - second.clientY);
      if (zoomAllowed.current && distance && pinchDistance) {
        queueZoom(Math.log(distance / pinchDistance), {
          x: (first.clientX + second.clientX) / 2,
          y: (first.clientY + second.clientY) / 2,
        });
      }
      pinchDistance = distance;
    }

    port.addEventListener('wheel', wheel, { passive: false });
    port.addEventListener('touchstart', pinch, { passive: false });
    port.addEventListener('touchmove', pinch, { passive: false });
    port.addEventListener('touchend', pinch);
    port.addEventListener('touchcancel', pinch);
    return () => {
      cancelAnimationFrame(frame);
      drag.current = null;
      port.removeEventListener('wheel', wheel);
      port.removeEventListener('touchstart', pinch);
      port.removeEventListener('touchmove', pinch);
      port.removeEventListener('touchend', pinch);
      port.removeEventListener('touchcancel', pinch);
    };
  }, [changeZoom, view, horizontalScroll, rtl]);

  function onPointerDown(event: PointerEvent<HTMLDivElement>) {
    if (event.isPrimary) suppressClick.current = false;
    if (event.pointerType !== 'mouse' || event.button !== 0) return;
    if (event.target instanceof Element && event.target.closest('button, a, input, textarea, select, [contenteditable], [data-reader-finish-frame]')) return;
    const port = event.currentTarget;
    const { left, top } = port.getBoundingClientRect();
    const x = event.clientX - left - port.clientLeft;
    const y = event.clientY - top - port.clientTop;
    if (x < 0 || y < 0 || x >= port.clientWidth || y >= port.clientHeight) return;
    drag.current = { id: event.pointerId, x: event.clientX, y: event.clientY, left: port.scrollLeft, top: port.scrollTop };
    port.setPointerCapture(event.pointerId);
  }

  function onPointerMove(event: PointerEvent<HTMLDivElement>) {
    const start = drag.current;
    if (!start || start.id !== event.pointerId) return;
    const dx = event.clientX - start.x;
    const dy = event.clientY - start.y;
    if (!suppressClick.current && Math.hypot(dx, dy) < 4) return;
    suppressClick.current = true;
    const port = event.currentTarget;
    port.dataset.dragging = 'true';
    port.scrollLeft = start.left - dx;
    port.scrollTop = start.top - dy;
  }

  function endDrag(event: PointerEvent<HTMLDivElement>) {
    if (drag.current?.id !== event.pointerId) return;
    drag.current = null;
    delete event.currentTarget.dataset.dragging;
  }

  return {
    viewport, canvas, zoom, changeZoom, resetZoom, suppressClick,
    mouseDrag: { onPointerDown, onPointerMove, onLostPointerCapture: endDrag },
  };
}
