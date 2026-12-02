import { ArrowLeft, BookOpen, Eye, EyeOff, Info, Settings2, ZoomIn, ZoomOut } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { getCsrfToken } from './api';
import { formatSize, pageCountLabel } from './library';
import type { ReaderReleaseContext } from './library';
import { ReaderReleaseMenu } from './ReaderReleaseMenu';
import { EditReleaseTags } from './ReleaseTagsEditor';
import { ReaderPagination } from './ReaderPagination';
import type { ReadingDirection } from './ReaderPagination';
import { MetadataDescription, MetadataStatus } from './SeriesInfo';
import type { Metadata } from './SeriesInfo';
import { ActionLink, Button, Modal, SegmentedControl } from './ui';

type Progress = { pageIndex: number; revision: number; completed: boolean };
type Book = { title: string; pageCount: number; progress: Progress;
  series: { title: string | null; releaseTitle: string | null; volume: string | null; chapters: string[]; metadata: Metadata | null } | null;
  file: { id: string; rootId: string; relativePath: string; rootPath: string; format: string; size: number; modifiedAt: string; sha256: string };
};
type Update = { updateId: string; baseRevision: number; pageIndex: number; completed?: boolean };
type Fit = 'page' | 'width' | 'original';
const fitKey = 'manga-organizer-reader-fit';
const directionKey = 'manga-organizer-reader-direction';
const fitOptions = [{ value: 'page', label: 'Fit page' }, { value: 'width', label: 'Fit width' },
  { value: 'original', label: 'Original size' }] as const;
const directions = [{ value: 'rtl', label: 'Right to left' }, { value: 'ltr', label: 'Left to right' }] as const;
const headerButton = 'size-11 shrink-0 px-0 py-0';

function readFit(): Fit {
  try {
    const stored = localStorage.getItem(fitKey);
    if (stored === 'width' || stored === 'original') return stored;
  } catch {
    // A blocked storage setting still allows reading with the default fit.
  }
  return 'page';
}

function readDirection(): ReadingDirection {
  try {
    if (localStorage.getItem(directionKey) === 'ltr') return 'ltr';
  } catch {
    // Use the default direction if storage is unavailable.
  }
  return 'rtl';
}

function chapterLabel(chapters: string[]) {
  if (chapters.length < 2) return chapters[0];
  const first = Number(chapters[0]);
  if (Number.isInteger(first) && chapters.every((chapter, index) => chapter === String(first + index))) {
    return chapters[0] + '–' + chapters.at(-1);
  }
  return chapters.slice(0, 3).join(', ') + (chapters.length > 3 ? ` (+${chapters.length - 3})` : '');
}

function ReaderImage({ src, alt, fit, zoom, onLoad, onError }: {
  src: string; alt: string; fit: Fit; zoom: number; onLoad: () => void; onError: () => void;
}) {
  const [size, setSize] = useState<{ width: number; height: number } | null>(null);
  const base = size && (fit === 'original' ? `${size.width}px` : fit === 'width' ? '100cqw'
    : `min(100cqw, ${100 * size.width / size.height}cqh)`);

  return <img src={src} alt={alt} draggable={false} className="block h-auto max-w-none shrink-0 select-none"
    style={base ? { width: `calc(${base} * ${zoom / 100})` } : { visibility: 'hidden' }}
    onLoad={event => {
      setSize({ width: event.currentTarget.naturalWidth, height: event.currentTarget.naturalHeight });
      onLoad();
    }} onError={onError} />;
}

function updateId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6]! & 15) | 64;
  bytes[8] = (bytes[8]! & 63) | 128;
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
}

export function Reader({ contentId, back, backLabel, onSignedOut, fileId, rootId, seriesKey, preview, releaseContext }: {
  contentId: string; back: string; backLabel: string; onSignedOut: () => void; fileId?: string; rootId?: string; seriesKey?: string; preview: boolean; releaseContext: ReaderReleaseContext;
}) {
  const url = '/api/reader/' + contentId;
  const source = new URLSearchParams();
  if (fileId) source.set('file', fileId);
  if (rootId) source.set('root', rootId);
  if (seriesKey) source.set('series', seriesKey);
  const bookUrl = source.size ? url + '?' + source.toString() : url;
  const [releaseRevision, setReleaseRevision] = useState(0);
  const [book, setBook] = useState<Book | null>(null);
  const [page, setPage] = useState(0);
  const [loaded, setLoaded] = useState<number | null>(null);
  const [showControls, setShowControls] = useState(true);
  const [dialog, setDialog] = useState<'settings' | 'series' | 'file' | null>(null);
  const [fit, setFit] = useState(readFit);
  const [direction, setDirection] = useState(readDirection);
  const [zoom, setZoom] = useState(100);
  const [bookError, setBookError] = useState('');
  const [pageError, setPageError] = useState(false);
  const [progress, setProgress] = useState<Progress>({ pageIndex: 0, revision: 0, completed: false });
  const [conflict, setConflict] = useState<Progress | null>(null);
  const [failed, setFailed] = useState(false);
  const [saving, setSaving] = useState(false);
  const latest = useRef(progress);
  const blocked = useRef(false);
  const retry = useRef<Update | null>(null);
  const active = useRef(true);
  const serial = useRef(Promise.resolve());
  const visibilityButton = useRef<HTMLButtonElement>(null);
  const restoreControlsFocus = useRef(false);
  const series = book?.series;
  const title = series?.releaseTitle ?? series?.title ?? book?.title ?? 'Reader';
  const chapters = series && chapterLabel(series.chapters);
  const heading = [title, series?.volume && `Vol. ${series.volume}`, chapters && `Ch. ${chapters}`].filter(Boolean).join(' · ');
  const forwardOnLeft = direction === 'rtl';

  useEffect(() => {
    if (restoreControlsFocus.current) {
      visibilityButton.current?.focus({ preventScroll: true });
      restoreControlsFocus.current = false;
    }
  }, [showControls]);

  function toggleControls() {
    restoreControlsFocus.current = true;
    setShowControls(value => !value);
  }

  function changeFit(value: Fit) {
    setFit(value);
    try {
      localStorage.setItem(fitKey, value);
    } catch {
      // The setting remains active for this reader session.
    }
  }

  function changeDirection(value: ReadingDirection) {
    setDirection(value);
    try {
      localStorage.setItem(directionKey, value);
    } catch {
      // The setting remains active for this reader session.
    }
  }

  useEffect(() => {
    const request = new AbortController();
    active.current = true;

    async function open() {
      const response = await fetch(bookUrl, { signal: request.signal });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const body = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(body?.message ?? 'Could not open this file.');
      }
      const details = await response.json() as Book;
      if (request.signal.aborted) return;
      if (!preview) {
        latest.current = details.progress;
        setProgress(details.progress);
        setPage(Math.min(details.progress.pageIndex, details.pageCount - 1));
      }
      setBook(details);
    }

    void open().catch(error => {
      if (!request.signal.aborted) setBookError(error instanceof Error ? error.message : 'Could not open this file.');
    });
    return () => {
      active.current = false;
      request.abort();
    };
  }, [bookUrl, onSignedOut, preview]);

  function move(amount: number) {
    if (!book) return;
    setPage(current => Math.max(0, Math.min(book.pageCount - 1, current + amount)));
    setPageError(false);
  }

  useEffect(() => {
    if (!book) return;
    function key(event: KeyboardEvent) {
      if (event.defaultPrevented || dialog || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey ||
        (event.target instanceof HTMLElement && event.target.closest('input, textarea, select, [contenteditable], dialog, [popover]'))) return;
      if (event.key === 'Escape' && !showControls) {
        restoreControlsFocus.current = true;
        setShowControls(true);
        return;
      }
      const forward = forwardOnLeft ? 'ArrowLeft' : 'ArrowRight';
      const backward = forwardOnLeft ? 'ArrowRight' : 'ArrowLeft';
      const step = event.key === forward ? 1 : event.key === backward ? -1 : 0;
      if (step) {
        event.preventDefault();
        setPage(current => Math.max(0, Math.min(book!.pageCount - 1, current + step)));
        setPageError(false);
      }
    }
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  }, [book, dialog, forwardOnLeft, showControls]);

  async function write(update: Update) {
    if (active.current) setSaving(true);
    try {
      const response = await fetch(url + '/progress', {
        method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() },
        body: JSON.stringify(update),
      });
      if (response.status === 401) {
        onSignedOut();
        return;
      }
      if (response.status === 409) {
        const saved = await response.json() as Progress;
        blocked.current = true;
        retry.current = null;
        if (active.current) { setConflict(saved); setFailed(false); }
        return;
      }
      if (!response.ok) throw new Error();
      const saved = await response.json() as Progress;
      latest.current = saved;
      retry.current = null;
      if (active.current) { setProgress(saved); setFailed(false); }
    } catch {
      retry.current = update;
      if (active.current) setFailed(true);
    } finally {
      if (active.current) setSaving(false);
    }
  }

  function savePosition(pageIndex: number, completed?: boolean) {
    if (preview) return;
    serial.current = serial.current.then(async () => {
      if (blocked.current || retry.current) return;
      const current = latest.current;
      if (completed === undefined && current.revision > 0 && current.pageIndex === pageIndex) return;
      await write({ updateId: updateId(), baseRevision: current.revision, pageIndex, completed });
    });
  }

  function acceptSavedPosition() {
    if (!conflict) return;
    latest.current = conflict;
    setProgress(conflict);
    setPage(conflict.pageIndex);
    setPageError(false);
    setConflict(null);
    blocked.current = false;
  }

  function retryPosition() {
    serial.current = serial.current.then(async () => {
      if (!retry.current || blocked.current) return;
      await write(retry.current);
      if (!retry.current && !blocked.current && loaded !== null && loaded === page && latest.current.pageIndex !== page) {
        await write({ updateId: updateId(), baseRevision: latest.current.revision, pageIndex: page });
      }
    });
  }

  return (
    <main className="reader-shell flex h-dvh flex-col overflow-hidden bg-reader-canvas text-reader-ink
      ps-[env(safe-area-inset-left)] pe-[env(safe-area-inset-right)] pt-[env(safe-area-inset-top)] pb-[env(safe-area-inset-bottom)]">
      {(showControls || !book) && <header className="flex shrink-0 flex-wrap items-center justify-between gap-x-2 gap-y-1 border-b border-line
        bg-reader-panel px-3 py-2 lg:grid lg:grid-cols-[minmax(17.25rem,1fr)_minmax(0,2fr)_minmax(17.25rem,1fr)]">
        <ActionLink variant="ghost" icon={ArrowLeft} href={back} className="justify-self-start">{backLabel}</ActionLink>
        <div className="order-last w-full min-w-0 text-center lg:order-0">
          {preview && <p className="m-0 text-xs text-reader-muted">Import preview</p>}
          <h1 className="m-0 line-clamp-2 text-lg leading-tight font-semibold wrap-anywhere" title={heading}>{heading}</h1>
          {book && <p className="m-0 truncate text-sm text-reader-muted" title={book.title}>{book.title}</p>}
        </div>
        {book && <div className="ms-auto flex gap-0.5 justify-self-end">
          <Button className={headerButton} variant="ghost" icon={Settings2} aria-label="Reader settings" title="Reader settings" onClick={() => setDialog('settings')} />
          <Button className={headerButton} ref={visibilityButton} variant="ghost" icon={EyeOff} aria-label="Hide controls" title="Hide controls" onClick={toggleControls} />
          <Button className={headerButton} variant="ghost" icon={BookOpen} aria-label="Series metadata" title="Series metadata" onClick={() => setDialog('series')} />
          <ReaderReleaseMenu url={url + '/releases'} source={source.toString()} contentId={contentId}
            preview={preview} context={releaseContext} revision={releaseRevision} className={headerButton} onSignedOut={onSignedOut} />
          <EditReleaseTags rootId={book.file.rootId} fileId={book.file.id} iconOnly className={headerButton}
            onSignedOut={onSignedOut} onSaved={() => setReleaseRevision(value => value + 1)} />
          <Button className={headerButton} variant="ghost" icon={Info} aria-label="File details" title="File details" onClick={() => setDialog('file')} />
        </div>}
      </header>}
      {!book && !bookError && <p role="status" className="px-4">Checking archive pages…</p>}
      {bookError && <p role="alert" className="px-4 text-danger">{bookError}</p>}
      {conflict && <div className="mx-auto my-3 flex w-fit flex-wrap items-center gap-3 rounded-xl border border-warning p-3">
        <span role="status">Another device saved page {conflict.pageIndex + 1}.</span>
        <Button onClick={acceptSavedPosition}>Use saved position</Button>
      </div>}
      {failed && <div className="mx-auto my-3 flex w-fit flex-wrap items-center gap-3 rounded-xl border border-warning p-3">
        <span role="alert">Reading progress could not be saved.</span>
        <Button onClick={retryPosition} disabled={saving}>Retry save</Button>
      </div>}
      {book && <div key={page} aria-label="Reading page" className="min-h-0 min-w-0 flex-1 overflow-auto [container-type:size]"
        onClick={event => {
          if (showControls || zoom !== 100 || fit !== 'page' || pageError) return;
          const bounds = event.currentTarget.getBoundingClientRect();
          const position = (event.clientX - bounds.left) / bounds.width;
          if (position < .25) move(forwardOnLeft ? 1 : -1);
          else if (position > .75) move(forwardOnLeft ? -1 : 1);
          else toggleControls();
        }}>
        <div className="flex min-h-full min-w-full w-max items-center justify-center">
          {pageError ? <p role="alert" className="w-[100cqw] p-4 text-center text-danger">This page changed or could not be read. Return to the folder and rescan.</p> :
            <ReaderImage src={url + '/pages/' + page} alt={'Page ' + (page + 1) + ' of ' + book.pageCount} fit={fit} zoom={zoom}
              onLoad={() => { setLoaded(page); savePosition(page); }} onError={() => { setLoaded(null); setPageError(true); }} />}
        </div>
      </div>}
      {book && showControls && <ReaderPagination page={page + 1} count={book.pageCount} direction={direction}
        onPage={number => { setPage(number - 1); setPageError(false); }}>
        {!preview && (progress.completed ? <Button variant="ghost" disabled={saving || !!conflict || failed} onClick={() => savePosition(page, false)}>Mark unread</Button> :
          page + 1 === book.pageCount && <Button disabled={saving || !!conflict || failed || loaded !== page}
            onClick={() => savePosition(page, true)}>Mark finished</Button>)}
      </ReaderPagination>}
      {book && !showControls && <Button ref={visibilityButton} icon={Eye} aria-label="Show controls" title="Show controls"
        className="fixed end-[max(.75rem,env(safe-area-inset-right))] bottom-[max(.75rem,env(safe-area-inset-bottom))]"
        onClick={toggleControls} />}
      {dialog === 'settings' && <Modal title="Reader settings" onClose={() => setDialog(null)} className="bg-reader-panel">
        <div className="grid gap-4">
          <SegmentedControl label="Reading direction" options={directions} value={direction} onChange={changeDirection} />
          <SegmentedControl label="Image fitting" options={fitOptions} value={fit} onChange={changeFit} />
          <div className="action-row" role="group" aria-label="Page zoom">
            <Button variant="secondary" icon={ZoomOut} aria-label="Zoom out" disabled={zoom <= 50} onClick={() => setZoom(zoom - 25)} />
            <output className="min-w-14 text-center tabular-nums" aria-live="polite">{zoom}%</output>
            <Button variant="secondary" icon={ZoomIn} aria-label="Zoom in" disabled={zoom >= 300} onClick={() => setZoom(zoom + 25)} />
            <Button variant="ghost" onClick={() => setZoom(100)} disabled={zoom === 100}>Reset zoom</Button>
          </div>
        </div>
      </Modal>}
      {dialog === 'series' && <Modal title="Series metadata" onClose={() => setDialog(null)}>
        <div className="grid gap-4">
          <strong>{series?.title ?? book?.title}</strong>
          {series?.metadata ? <><MetadataStatus metadata={series.metadata} showProviderLink />
            <MetadataDescription metadata={series.metadata} /></> :
            <p className="m-0 text-sm text-muted">No series metadata has been assigned.</p>}
        </div>
      </Modal>}
      {dialog === 'file' && book && <Modal title="File details" onClose={() => setDialog(null)}>
        <dl className="m-0 grid gap-3 text-sm wrap-anywhere">
          <div><dt className="text-muted">Filename</dt><dd>{book.title}</dd></div>
          <div><dt className="text-muted">Library folder</dt><dd><code>{book.file.rootPath}</code></dd></div>
          <div><dt className="text-muted">Relative path</dt><dd><code>{book.file.relativePath}</code></dd></div>
          <div><dt className="text-muted">Format and size</dt><dd>{book.file.format} · {formatSize(book.file.size)}</dd></div>
          <div><dt className="text-muted">Readable pages</dt><dd>{pageCountLabel(book.pageCount)}</dd></div>
          <div><dt className="text-muted">Modified</dt><dd>{new Date(book.file.modifiedAt).toLocaleString()}</dd></div>
          <div><dt className="text-muted">SHA-256</dt><dd><code>{book.file.sha256}</code></dd></div>
        </dl>
      </Modal>}
    </main>
  );
}
