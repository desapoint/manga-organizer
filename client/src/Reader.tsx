import { ArrowLeft, BookOpen, Eye, EyeOff, Info, Settings2 } from 'lucide-react';
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { getCsrfToken } from './api';
import { formatSize, pageCountLabel, ROOTS_URL, seriesReaderHref } from './library';
import type { ReaderReleaseContext } from './library';
import { ReaderCanvas } from './ReaderCanvas';
import { ReaderScroll } from './ReaderScroll';
import type { ReaderPageSize, ScrollPosition, ScrollTarget } from './ReaderScroll';
import { putReaderPreferences, readBrowserReaderSettings, ReaderPreferenceFields, readerProfileChoices, readerProfileUrl,
  resolveReaderPreferences, useReaderSettingsWrites } from './ReaderPreferences';
import type { ProfileConfiguration, ReaderPreferences, ReaderProfileChoice, ReaderSettings } from './ReaderPreferences';
import { ReaderReleaseMenu } from './ReaderReleaseMenu';
import { EditReleaseTags } from './ReleaseTagsEditor';
import { ReaderPagination } from './ReaderPagination';
import { MetadataDescription, MetadataStatus } from './SeriesInfo';
import { Select } from './Select';
import { useToast } from './Toast';
import type { Metadata } from './SeriesInfo';
import { ActionLink, Button, Modal } from './ui';
import { useReaderGestures } from './useReaderGestures';

type ReadingPosition = { pageIndex: number; scrollOffset?: number };
type Progress = ReadingPosition & { revision: number; completed: boolean };
type Book = { title: string; pageCount: number; progress: Progress;
  pageSizes: ReaderPageSize[];
  canSaveProfile: boolean;
  preferences: ReaderPreferences;
  series: { title: string | null; releaseTitle: string | null; volume: string | null; chapters: string[]; metadata: Metadata | null } | null;
  file: { id: string; rootId: string; seriesKey: string; relativePath: string; rootPath: string; format: string; size: number; modifiedAt: string; sha256: string };
};
type Update = ReadingPosition & { updateId: string; baseRevision: number; completed?: boolean };
type Continuation = { contentId: string; fileId: string; rootId: string; seriesKey: string;
  volume: string | null; chapter: string | null; volumeArchive: boolean };
const headerButton = 'size-11 shrink-0 px-0 py-0';

function chosenProfile(preferences: ReaderPreferences): ReaderProfileChoice {
  return preferences.series ? 'custom' : preferences.profile ?? 'automatic';
}

function pageRange(page: number, count: number, layout: ReaderSettings['layout']) {
  if (layout === 'single' || page === 0) return [page, page] as const;
  const first = page - (page + 1) % 2;
  return [first, Math.min(first + 1, count - 1)] as const;
}

function chapterLabel(chapters: string[]) {
  if (chapters.length < 2) return chapters[0];
  const first = Number(chapters[0]);
  if (Number.isInteger(first) && chapters.every((chapter, index) => chapter === String(first + index))) {
    return chapters[0] + '–' + chapters.at(-1);
  }
  return chapters.slice(0, 3).join(', ') + (chapters.length > 3 ? ` (+${chapters.length - 3})` : '');
}

function updateId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6]! & 15) | 64;
  bytes[8] = (bytes[8]! & 63) | 128;
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
}

export function Reader({ contentId, back, backLabel, onSignedOut, fileId, rootId, seriesKey, intake, doNotTrack, releaseContext }: {
  contentId: string; back: string; backLabel: string; onSignedOut: () => void; fileId?: string; rootId?: string; seriesKey?: string;
  intake: boolean; doNotTrack: boolean; releaseContext: ReaderReleaseContext;
}) {
  const url = '/api/reader/' + contentId;
  const source = new URLSearchParams();
  if (fileId) source.set('file', fileId);
  if (rootId) source.set('root', rootId);
  if (seriesKey) source.set('series', seriesKey);
  if (intake) source.set('preview', 'true');
  const bookUrl = source.size ? url + '?' + source.toString() : url;
  const [releaseRevision, setReleaseRevision] = useState(0);
  const [book, setBook] = useState<Book | null>(null);
  const [{ page, forward }, setNavigation] = useState({ page: 0, forward: false });
  const [scrollTarget, setScrollTarget] = useState<ScrollTarget>({ page: 0, offset: 0 });
  const scrollPosition = useRef<ScrollPosition>({ page: 0, offset: 0 });
  const [settled, setSettled] = useState<{ view: string | null; readable: boolean } | null>(null);
  const [showControls, setShowControls] = useState(true);
  const [dialog, setDialog] = useState<'settings' | 'series' | 'file' | null>(null);
  const [readerSettings, setReaderSettings] = useState(readBrowserReaderSettings);
  const [profileChoice, setProfileChoice] = useState<ReaderProfileChoice>('automatic');
  const [selectingProfile, setSelectingProfile] = useState(false);
  const { writing: writingSettings, enqueue } = useReaderSettingsWrites();
  const notify = useToast();
  const { fit, layout, direction, zoneWidth, mode } = readerSettings;
  const paged = mode === 'paged';
  const [first, last] = pageRange(page, book?.pageCount ?? 1, paged ? layout : 'single');
  const view = book ? paged ? `${first}:${last}` : mode : null;
  const pageStatus = settled && settled.view === view ? settled.readable ? 'ready' : 'error' : 'loading';
  const { viewport, canvas, zoom, changeZoom, resetZoom, mouseDrag, suppressClick } = useReaderGestures(view, mode === 'horizontal', direction === 'rtl');
  const previousPage = useRef<{ page: number; view: string } | null>(null);
  const [bookError, setBookError] = useState('');
  const [progress, setProgress] = useState<Progress>({ pageIndex: 0, revision: 0, completed: false });
  const [conflict, setConflict] = useState<Progress | null>(null);
  const [failed, setFailed] = useState(false);
  const [saving, setSaving] = useState(false);
  const latest = useRef(progress);
  const blocked = useRef(false);
  const retry = useRef<Update | null>(null);
  const qualifiedPosition = useRef<ReadingPosition | null>(null);
  const active = useRef(true);
  const serial = useRef(Promise.resolve());
  const visibilityButton = useRef<HTMLButtonElement>(null);
  const restoreControlsFocus = useRef(false);
  const series = book?.series;
  const title = series?.releaseTitle ?? series?.title ?? book?.title ?? 'Reader';
  const chapters = series && chapterLabel(series.chapters);
  const heading = [title, series?.volume && `Vol. ${series.volume}`, chapters && `Ch. ${chapters}`].filter(Boolean).join(' · ');
  const controlDirection = mode === 'vertical' ? 'ltr' : direction;
  const forwardOnLeft = controlDirection === 'rtl';
  const atEnd = !!book && last + 1 === book.pageCount;
  const [nextRelease, setNextRelease] = useState<Continuation | null>(null);
  const continuation = atEnd && pageStatus === 'ready' ? nextRelease : null;
  const nextLabel = continuation ? continuation.volumeArchive ? 'Next volume' : 'Next chapter' : 'Next page';
  const nextHref = continuation && seriesReaderHref(continuation.contentId, continuation.rootId, continuation.seriesKey, intake,
    { fileId: continuation.fileId, volume: continuation.volume, chapter: continuation.chapter ?? undefined, doNotTrack });

  useLayoutEffect(() => setSettled(null), [view]);
  useLayoutEffect(() => {
    const previous = previousPage.current;
    previousPage.current = view === null ? null : { page, view };
    if (view !== null && previous && previous.page !== page && previous.view !== view) resetZoom(100);
  }, [page, view, resetZoom]);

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

  function applyReaderSettings(settings: ReaderSettings) {
    if (settings.layout !== layout || settings.mode !== mode) setNavigation(current => ({ ...current, forward: false }));
    if (settings.mode !== mode && settings.mode !== 'paged') {
      const saved = qualifiedPosition.current ?? latest.current;
      const resume = saved.pageIndex === page && page > 0;
      const offset = saved.pageIndex === page ? saved.scrollOffset ?? 0 : 0;
      setScrollTarget({ page, offset: paged ? offset : scrollPosition.current.offset, resume });
    }
    setReaderSettings(settings);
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
      const settings = resolveReaderPreferences(details.preferences);
      setProfileChoice(chosenProfile(details.preferences));
      setReaderSettings(settings);
      if (!doNotTrack) {
        latest.current = details.progress;
        setProgress(details.progress);
        const page = Math.min(details.progress.pageIndex, details.pageCount - 1);
        setNavigation({ page, forward: false });
        setScrollTarget({ page, offset: details.progress.scrollOffset ?? 0, resume: true });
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
  }, [bookUrl, onSignedOut, doNotTrack]);

  useEffect(() => {
    if (!atEnd) return;
    const request = new AbortController();
    const query = new URLSearchParams(bookUrl.split('?', 2)[1]);
    if (intake) query.set('preview', 'true');
    setNextRelease(null);
    fetch(`${url}/next?${query}`, { signal: request.signal }).then(async response => {
      if (response.status === 401) return onSignedOut();
      if (response.status !== 200) return;
      const release = await response.json() as Continuation;
      if (!request.signal.aborted) setNextRelease(release);
    }).catch(() => {});
    return () => request.abort();
  }, [atEnd, bookUrl, intake, onSignedOut, url]);

  const seriesProfileUrl = book ? `${ROOTS_URL}/${book.file.rootId}/series/${book.file.seriesKey}/reader-profile` : '';

  function updateSeriesSettings(settings: ReaderSettings) {
    setProfileChoice('custom');
    applyReaderSettings(settings);
    if (!book?.canSaveProfile) return;
    enqueue(seriesProfileUrl, async () => {
      try {
        const response = await putReaderPreferences(seriesProfileUrl, { profile: 'custom', settings });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        notify('success', 'Custom reader settings saved.');
      } catch {
        notify('error', 'Could not save custom reader settings.');
      }
    });
  }

  async function selectProfile(profile: ReaderProfileChoice) {
    if (!book || profile === 'custom' || selectingProfile || writingSettings) return;
    setSelectingProfile(true);
    try {
      if (book.canSaveProfile) {
        const response = await putReaderPreferences(seriesProfileUrl, { profile, settings: null });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        const saved = await response.json() as ReaderPreferences;
        setProfileChoice(chosenProfile(saved));
        applyReaderSettings(resolveReaderPreferences(saved));
        notify('success', 'Series reader profile saved.');
      } else {
        const response = await fetch(readerProfileUrl);
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        const configuration = await response.json() as ProfileConfiguration;
        const named = profile === 'default' || profile === 'automatic' ? undefined : configuration.profiles[profile];
        const settings = named?.custom ?? named?.inherited ?? configuration.defaults ?? readBrowserReaderSettings();
        setProfileChoice(profile);
        applyReaderSettings(settings);
      }
    } catch {
      notify('error', book.canSaveProfile ? 'Could not save the series reader profile.' : 'Could not load the reader profile.');
    } finally {
      setSelectingProfile(false);
    }
  }

  const move = useCallback((amount: number) => {
    if (!book) return;
    if (amount > 0 && atEnd && nextHref) {
      window.location.hash = nextHref;
      return;
    }
    if (!paged) {
      const current = scrollPosition.current.page;
      const target = current + amount;
      if (target >= 0 && target < book.pageCount) {
        setScrollTarget({ page: target, offset: 0, forward: amount > 0 && pageStatus === 'ready' });
      }
      return;
    }
    setNavigation(current => {
      const [start, end] = pageRange(current.page, book.pageCount, layout);
      if (amount > 0) return end + 1 < book.pageCount
        ? { page: end + 1, forward: pageStatus === 'ready' && current.page === page } : current;
      return start > 0 ? { page: pageRange(start - 1, book.pageCount, layout)[0], forward: false } : current;
    });
  }, [atEnd, book, layout, nextHref, page, pageStatus, paged]);

  useEffect(() => {
    if (!book) return;
    function key(event: KeyboardEvent) {
      if (event.defaultPrevented || dialog || event.altKey || event.ctrlKey || event.metaKey ||
        (event.target instanceof HTMLElement && event.target.closest('input, textarea, select, [contenteditable], dialog, [popover]'))) return;
      if (event.key === '+' || event.key === '=' || event.key === '-' || event.key === '0') {
        event.preventDefault();
        changeZoom(event.key === '0' ? 100 : zoom + (event.key === '-' ? -25 : 25));
        return;
      }
      if (event.shiftKey) return;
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
        move(step);
      }
    }
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  }, [book, changeZoom, dialog, forwardOnLeft, move, showControls, zoom]);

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

  function savePosition(pageIndex: number, completed?: boolean, scrollOffset?: number) {
    if (doNotTrack) return;
    qualifiedPosition.current = completed === undefined ? { pageIndex, scrollOffset } : null;
    serial.current = serial.current.then(async () => {
      if (blocked.current || retry.current) return;
      const current = latest.current;
      if (completed === undefined && current.revision > 0 && current.pageIndex === pageIndex
        && (scrollOffset === undefined || scrollOffset <= (current.scrollOffset ?? -1))) return;
      await write({ updateId: updateId(), baseRevision: current.revision, pageIndex, completed, scrollOffset });
    });
  }

  function acceptSavedPosition() {
    if (!conflict) return;
    latest.current = conflict;
    qualifiedPosition.current = null;
    setProgress(conflict);
    setNavigation({ page: conflict.pageIndex, forward: false });
    setScrollTarget({ page: conflict.pageIndex, offset: conflict.scrollOffset ?? 0, resume: true });
    setConflict(null);
    blocked.current = false;
  }

  function retryPosition() {
    serial.current = serial.current.then(async () => {
      if (!retry.current || blocked.current) return;
      await write(retry.current);
      const position = qualifiedPosition.current;
      const current = latest.current;
      if (!retry.current && !blocked.current && position && (current.pageIndex !== position.pageIndex
        || position.scrollOffset !== undefined && position.scrollOffset > (current.scrollOffset ?? -1))) {
        await write({ updateId: updateId(), baseRevision: current.revision, ...position });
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
          {doNotTrack && <p className="m-0 text-xs text-reader-muted">{intake ? 'Import preview' : 'Progress tracking off'}</p>}
          <h1 className="m-0 line-clamp-2 text-lg leading-tight font-semibold wrap-anywhere" title={heading}>{heading}</h1>
          {book && <p className="m-0 truncate text-sm text-reader-muted" title={book.title}>{book.title}</p>}
        </div>
        {book && <div className="ms-auto flex gap-0.5 justify-self-end">
          <Button className={headerButton} variant="ghost" icon={Settings2} aria-label="Reader settings" title="Reader settings" onClick={() => setDialog('settings')} />
          <Button className={headerButton} ref={visibilityButton} variant="ghost" icon={EyeOff} aria-label="Hide controls" title="Hide controls" onClick={toggleControls} />
          <Button className={headerButton} variant="ghost" icon={BookOpen} aria-label="Series metadata" title="Series metadata" onClick={() => setDialog('series')} />
          <ReaderReleaseMenu url={url + '/releases'} source={source.toString()} contentId={contentId}
            preview={intake} doNotTrack={doNotTrack} context={releaseContext} revision={releaseRevision} className={headerButton} onSignedOut={onSignedOut} />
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
      {book && <div className="relative isolate min-h-0 min-w-0 flex-1">
        <div key={view} ref={viewport} dir="ltr" aria-label="Reading page" tabIndex={paged ? undefined : 0}
          className={`absolute inset-0 overscroll-contain [container-type:size] [overflow-anchor:none]
            [touch-action:pan-x_pan-y] data-[dragging=true]:cursor-grabbing ${paged ? 'overflow-auto' :
                mode === 'vertical' ? 'overflow-x-auto overflow-y-scroll' : 'overflow-x-scroll overflow-y-auto'}`}
          {...mouseDrag}
          onClick={event => {
            if (suppressClick.current || event.detail === 0) return;
            const port = event.currentTarget;
            const bounds = port.getBoundingClientRect();
            const x = event.clientX - bounds.left;
            const y = event.clientY - bounds.top;
            if (x < port.clientLeft || y < port.clientTop || x >= port.clientLeft + port.clientWidth
              || y >= port.clientTop + port.clientHeight) return;
            const position = x / bounds.width;
            if (paged && zoneWidth > 0 && position < zoneWidth / 100) move(forwardOnLeft ? 1 : -1);
            else if (paged && zoneWidth > 0 && position >= 1 - zoneWidth / 100) move(forwardOnLeft ? -1 : 1);
            else if (!showControls && (!paged || zoom === 100 && fit === 'page') && pageStatus !== 'error') toggleControls();
          }}>
          {paged ? <ReaderCanvas viewport={viewport} canvas={canvas} url={url} first={first} last={last} count={book.pageCount} direction={direction}
            fit={fit} zoom={zoom} onSettled={readable => {
              setSettled({ view, readable });
              if (readable && forward && !conflict && last > (qualifiedPosition.current ?? latest.current).pageIndex) {
                savePosition(last);
              }
            }} /> : <ReaderScroll canvas={canvas} url={url} pages={book.pageSizes}
            settings={readerSettings} zoom={zoom} target={scrollTarget} onPosition={(position, status) => {
              scrollPosition.current = position;
              setNavigation(current => current.page === position.page ? current : { page: position.page, forward: false });
              if (status === 'loading') setSettled(null);
              else setSettled(current => current?.view === view && current.readable === (status === 'ready')
                ? current : { view, readable: status === 'ready' });
            }} onRead={position => {
              const saved = qualifiedPosition.current ?? latest.current;
              if (!conflict && (position.page > saved.pageIndex || position.page === saved.pageIndex && position.offset > (saved.scrollOffset ?? -1))) {
                savePosition(position.page, undefined, position.offset);
              }
            }} />}
        </div>
        {paged && pageStatus === 'error' && <p role="alert" className="pointer-events-none absolute inset-x-0 bottom-0 m-0 bg-reader-panel p-3 text-center text-danger">
          A page changed or could not be read. Return to the folder and rescan.
        </p>}
        {/* The scrollport handles pointer clicks so touch panning stays native. */}
        {paged && zoneWidth > 0 && (['left', 'right'] as const).map(side => {
          const step = (side === 'left') === forwardOnLeft ? 1 : -1;
          const label = `${step === 1 ? nextLabel : 'Previous page'} (${side} edge)`;
          return <button key={side} type="button" aria-label={label}
            disabled={step < 0 ? first === 0 : atEnd && !nextHref} onClick={() => move(step)}
            className={`reader-page-turn-zone pointer-events-none absolute inset-y-0 outline-offset-[-4px] ${side === 'left' ? 'left-0' : 'right-0'}
              ${dialog === 'settings' ? 'reader-page-turn-preview' : ''}`}
            style={{ width: `${zoneWidth}%` }} />;
        })}
      </div>}
      {book && showControls && <ReaderPagination first={first + 1} last={last + 1} count={book.pageCount} direction={controlDirection}
        spread={paged && layout === 'spread'}
        continuation={nextHref ? { href: nextHref, label: nextLabel } : undefined}
        onPage={number => {
          if (paged) {
            const [start] = pageRange(number - 1, book.pageCount, layout);
            setNavigation({ page: start, forward: false });
            return start + 1;
          }
          setScrollTarget({ page: number - 1, offset: 0 });
          return number;
        }} onMove={move}>
        {!doNotTrack && (progress.completed ? <Button variant="ghost" disabled={saving || !!conflict || failed} onClick={() => savePosition(progress.pageIndex, false)}>Mark unread</Button> :
          last + 1 === book.pageCount && <Button disabled={saving || !!conflict || failed || pageStatus !== 'ready'}
            onClick={() => savePosition(last, true)}>Mark finished</Button>)}
      </ReaderPagination>}
      {book && !showControls && <Button ref={visibilityButton} icon={Eye} aria-label="Show controls" title="Show controls"
        className="fixed end-[max(.75rem,env(safe-area-inset-right))] bottom-[max(.75rem,env(safe-area-inset-bottom))] z-10"
        onClick={toggleControls} />}
      {dialog === 'settings' && <Modal title="Reader settings" wide onClose={() => setDialog(null)}
        className="bg-reader-panel backdrop:bg-black/15!">
        <div className="@container grid gap-5" aria-busy={selectingProfile || writingSettings}>
          <Select label="Reader profile" value={profileChoice} className="max-w-64"
            options={readerProfileChoices.filter(option => option.value !== 'custom' || profileChoice === 'custom')}
            disabled={!book || selectingProfile || writingSettings} onChange={value => void selectProfile(value)} />
          {!book?.canSaveProfile && <p className="m-0 text-sm text-muted">Changes apply to this session.</p>}
          <ReaderPreferenceFields settings={readerSettings} onChange={updateSeriesSettings} disabled={!book || selectingProfile} />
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
