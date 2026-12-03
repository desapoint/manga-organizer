import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import type { Ref, RefObject } from 'react';
import type { ReadingDirection } from './ReaderPagination';

export type ReaderFit = 'page' | 'width' | 'height' | 'original';
type PageSize = { width: number; height: number };

export function ReaderCanvas({ viewport, canvas, url, first, last, count, direction, fit, zoom, onSettled }: {
  viewport: RefObject<HTMLDivElement | null>; canvas: Ref<HTMLDivElement>;
  url: string; first: number; last: number; count: number; direction: ReadingDirection;
  fit: ReaderFit; zoom: number; onSettled: (readable: boolean) => void;
}) {
  const [sizes, setSizes] = useState<Partial<Record<number, PageSize | null>>>({});
  const notified = useRef(false);
  const pages = first === last ? [first] : [first, last];
  const settled = pages.every(page => sizes[page] !== undefined);
  const readable = settled && pages.every(page => sizes[page] !== null);

  useLayoutEffect(() => {
    const port = viewport.current;
    if (!settled || !port) return;
    // The scrollport stays LTR to keep its native vertical scrollbar on the right.
    port.scrollLeft = direction === 'rtl' ? port.scrollWidth - port.clientWidth : 0;
  }, [settled, direction, viewport]);

  useEffect(() => {
    if (!settled || notified.current) return;
    notified.current = true;
    onSettled(readable);
  }, [settled, readable, onSettled]);

  const width = pages.reduce((sum, page) => sum + (sizes[page]?.width ?? 0), 0);
  const height = Math.max(...pages.map(page => sizes[page]?.height ?? 0));
  const aspect = height ? width / height : 0;
  const frameSize = `${Math.max(100, zoom)}%`;
  const canvasSize = `${Math.min(100, zoom)}%`;
  const widthBase = fit === 'original' ? `${width}px` : `min(100cqw, ${aspect * 100}cqh)`;
  const frameStyle = fit === 'width' ? { width: frameSize } : fit === 'height' ? { height: frameSize } : undefined;
  const canvasStyle = !settled || !aspect ? undefined
    : fit === 'width' ? { width: canvasSize }
    : fit === 'height' ? { height: canvasSize, aspectRatio: `${width} / ${height}` }
    : { width: `calc(${widthBase} * ${zoom / 100})` };

  return <div className="flex min-h-full min-w-full w-max items-center justify-center" style={frameStyle}>
    <div ref={canvas} className={`flex shrink-0 items-center ${direction === 'rtl' ? 'flex-row-reverse' : ''}`} style={canvasStyle}>
      {pages.map(page => {
        const size = sizes[page];
        return <img key={page} src={url + '/pages/' + page} alt={`Page ${page + 1} of ${count}`}
          draggable={false} className="block h-auto max-w-none shrink-0 select-none"
          style={settled && size ? { width: `${100 * size.width / width}%` } : { display: 'none' }}
          onLoad={event => {
            const { naturalWidth, naturalHeight } = event.currentTarget;
            setSizes(previous => ({ ...previous, [page]: naturalWidth && naturalHeight ? { width: naturalWidth, height: naturalHeight } : null }));
          }}
          onError={() => setSizes(previous => ({ ...previous, [page]: null }))} />;
      })}
    </div>
  </div>;
}
