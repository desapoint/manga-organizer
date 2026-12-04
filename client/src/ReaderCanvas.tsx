import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import type { Ref, RefObject } from 'react';
import type { ReadingDirection } from './ReaderPagination';

export type ReaderFit = 'page' | 'width' | 'height' | 'original';
type PageSize = { width: number; height: number };

export function ReaderCanvas({ viewport, canvas, pageUrl, first, last, pageSizes, direction, fit, zoom, onSettled }: {
  viewport: RefObject<HTMLDivElement | null>; canvas: Ref<HTMLDivElement>;
  pageUrl: (page: number) => string; first: number; last: number; pageSizes: PageSize[]; direction: ReadingDirection;
  fit: ReaderFit; zoom: number; onSettled: (readable: boolean) => void;
}) {
  const [loaded, setLoaded] = useState<Partial<Record<number, PageSize | null>>>({});
  const notified = useRef(false);
  const pages = first === last ? [first] : [first, last];
  const settled = pages.every(page => loaded[page] !== undefined);
  const readable = settled && pages.every(page => loaded[page] !== null);
  const displayedSize = (page: number) => loaded[page] ?? pageSizes[page]!;
  const width = pages.reduce((sum, page) => sum + displayedSize(page).width, 0);
  const height = Math.max(...pages.map(page => displayedSize(page).height));

  useLayoutEffect(() => {
    const port = viewport.current;
    if (!port) return;
    // The scrollport stays LTR to keep its native vertical scrollbar on the right.
    port.scrollLeft = direction === 'rtl' ? port.scrollWidth - port.clientWidth : 0;
  }, [direction, viewport, width, height]);

  useEffect(() => {
    if (!settled || notified.current) return;
    notified.current = true;
    onSettled(readable);
  }, [settled, readable, onSettled]);

  const aspect = width / height;
  const frameSize = `${Math.max(100, zoom)}%`;
  const canvasSize = `${Math.min(100, zoom)}%`;
  const widthBase = fit === 'original' ? `${width}px` : `min(100cqw, ${aspect * 100}cqh)`;
  const frameStyle = fit === 'width' ? { width: frameSize } : fit === 'height' ? { height: frameSize } : undefined;
  const canvasStyle = fit === 'width' ? { width: canvasSize }
    : fit === 'height' ? { height: canvasSize, aspectRatio: `${width} / ${height}` }
    : { width: `calc(${widthBase} * ${zoom / 100})` };

  return <div className="flex min-h-full min-w-full w-max items-center justify-center" style={frameStyle}>
    <div ref={canvas} className={`flex shrink-0 items-center ${direction === 'rtl' ? 'flex-row-reverse' : ''}`} style={canvasStyle}>
      {pages.map(page => {
        const size = displayedSize(page);
        return <img key={page} src={pageUrl(page)} alt={`Page ${page + 1} of ${pageSizes.length}`}
          width={size.width} height={size.height} fetchPriority={page === first ? 'high' : 'auto'}
          draggable={false} className="block h-auto max-w-none shrink-0 select-none"
          style={{ width: `${100 * size.width / width}%` }}
          onLoad={event => {
            const { naturalWidth, naturalHeight } = event.currentTarget;
            setLoaded(previous => ({ ...previous, [page]: naturalWidth && naturalHeight
              ? { width: naturalWidth, height: naturalHeight } : null }));
          }}
          onError={() => setLoaded(previous => ({ ...previous, [page]: null }))} />;
      })}
    </div>
  </div>;
}
