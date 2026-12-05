import { ArrowLeft, Link2, RefreshCw, RotateCcw } from 'lucide-react';
import { useEffect, useEffectEvent, useState, type ReactNode } from 'react';
import { AniListSuggestionMenu } from './AniListSuggestionMenu';
import { getCsrfToken } from './api';
import { SelectionCheckbox } from './InventorySelection';
import { ROOTS_URL } from './library';
import { CoverPreview } from './SeriesCover';
import { AniListMatchSearchDialog, type Metadata } from './SeriesInfo';
import { useToast } from './Toast';
import { Button, Modal, ModalFooter } from './ui';

type Mode = 'missing' | 'all';
type Source = { id: string; label: string; description: string; canLink: boolean };
type Artwork = { thumbnail: string; large?: string };
type Origin = { source: string; observedAt?: string; reference?: string };
type Value = { text: string | null; origin: Origin; artwork?: Artwork };
type Field = { key: string; label: string; current: Value; candidates: Record<string, Value>; recommended: string; needsReview: boolean };
type Row = { seriesKey: string; title?: string; status: 'skipped' | 'failed' | 'ready' | 'unchanged' | 'updated'; fields: Field[];
  link?: { providerId: number; title: string; artwork?: Artwork; pending: boolean }; message?: string };
type Batch = { id: string; mode: Mode; state: 'checking' | 'ready' | 'applying' | 'complete' | 'failed'; total: number;
  sources: Source[]; rows: Row[]; error?: string };
type Choices = Record<string, Record<string, string>>;
const currentValue = 'current';

function selectedSource(choices: Choices, row: Row, field: Field) {
  return choices[row.seriesKey]?.[field.key] ?? field.recommended;
}

export function MetadataRefreshAction({ rootId, keys, visible, onSignedOut, onChanged, action, onClose }: {
  rootId: string; keys: string[]; visible: boolean; onSignedOut: () => void; onChanged: () => void;
  action?: (button: ReactNode) => ReactNode; onClose?: () => void;
}) {
  const url = `${ROOTS_URL}/${rootId}/metadata-refresh`;
  const [batch, setBatch] = useState<Batch | null>(null);
  const [sources, setSources] = useState<Source[] | null>(null);
  const [allowed, setAllowed] = useState<string[]>(['anilist']);
  const [open, setOpen] = useState(!action);
  const [prepare, setPrepare] = useState(true);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState('');
  const [choices, setChoices] = useState<Choices>({});
  const [reviewOnly, setReviewOnly] = useState(false);
  const notify = useToast();
  const active = batch?.state === 'checking' || batch?.state === 'applying';
  const applied = batch?.rows.filter(row => row.status === 'updated').length ?? 0;
  const failed = batch?.rows.filter(row => row.status === 'failed').length ?? 0;
  const pending = batch?.rows.flatMap(row => {
    const fields = Object.fromEntries(row.fields.flatMap(field => {
      const source = selectedSource(choices, row, field);
      return source !== currentValue && field.candidates[source] ? [[field.key, source]] : [];
    }));
    return Object.keys(fields).length || row.link?.pending ? [{seriesKey: row.seriesKey, fields, link: !!row.link?.pending}] : [];
  }) ?? [];
  const fieldCount = pending.reduce((sum, row) => sum + Object.keys(row.fields).length, 0);
  const linkCount = pending.filter(row => row.link).length;
  const refreshDone = useEffectEvent((status: Batch) => {
    const updated = status.rows.filter(row => row.status === 'updated').length;
    if (updated) onChanged();
    if (status.state === 'failed' || status.rows.some(row => row.status === 'failed'))
      notify('error', `${updated.toLocaleString()} series updated. See the review for errors.`);
    else if (updated) notify('success', `Updated metadata for ${updated.toLocaleString()} series.`);
  });

  useEffect(() => {
    if ((!visible && !active && !open) || sending) return;
    const request = new AbortController();
    let timer: number | undefined;
    async function poll() {
      try {
        const response = await fetch(url, { signal: request.signal, cache: 'no-store' });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        const status = response.status === 204 ? null : await response.json() as Batch;
        if (request.signal.aborted) return;
        if (status?.id !== batch?.id) setChoices({});
        setBatch(status);
        if (batch?.state === 'applying' && (status?.state === 'complete' || status?.state === 'failed')) refreshDone(status);
        if (status?.state === 'checking' || status?.state === 'applying') {
          setPrepare(false);
          timer = window.setTimeout(poll, 1000);
        }
      } catch {
        if (!request.signal.aborted) timer = window.setTimeout(poll, 3000);
      }
    }
    void poll();
    return () => { request.abort(); window.clearTimeout(timer); };
  }, [url, visible, active, batch?.id, batch?.state, open, sending, onSignedOut]);

  useEffect(() => {
    if (!open || !prepare) return;
    const request = new AbortController();
    void fetch(`${url}/sources`, { signal: request.signal }).then(async response => {
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const available = await response.json() as Source[];
      if (!request.signal.aborted) setSources(available);
    }).catch(() => { if (!request.signal.aborted) setError('Could not load metadata sources.'); });
    return () => request.abort();
  }, [open, prepare, url, onSignedOut]);

  async function send(path: string, data: object, target?: string) {
    setSending(true);
    setError('');
    try {
      const response = await fetch(url + path, { method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() }, body: JSON.stringify(data) });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const issue = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(issue?.message ?? 'Could not update library metadata.');
      }
      const next = await response.json() as Batch;
      if (target) setChoices(previous => { const updated = {...previous}; delete updated[target]; return updated; });
      if (!path) { setChoices({}); setReviewOnly(false); }
      setBatch(next);
      setPrepare(false);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not update library metadata.');
    } finally {
      setSending(false);
    }
  }

  function show() {
    setPrepare(!batch || (!active && keys.length > 0 &&
      (batch.state === 'complete' && !batch.rows.some(row => row.status === 'failed') ||
        batch.state === 'ready' && batch.rows.some(row => !keys.includes(row.seriesKey)))));
    setError('');
    setOpen(true);
  }

  function close() {
    if (sending || batch?.state === 'applying' && !action) return;
    setOpen(false);
    onClose?.();
  }

  function start(mode: Mode) { void send('', {mode, sources: allowed, seriesKeys: keys}); }
  const reviewCount = batch?.rows.flatMap(row => row.fields).filter(field => field.needsReview).length ?? 0;
  const allowStart = !sending && !active && keys.length > 0 && sources?.some(source => allowed.includes(source.id));
  const status = !batch ? '' : batch.state === 'checking' ? (batch.rows.length === batch.total ? 'Refreshing match…' : `Checked ${batch.rows.length} of ${batch.total} series…`)
    : batch.state === 'applying' ? `Applying updates · ${applied} series saved…` : batch.state === 'complete' ? `${applied} updated · ${failed} failed`
    : batch.state === 'failed' ? 'The batch stopped. Start a new preview to continue.'
    : `${batch.rows.length} series · ${fieldCount} field ${fieldCount === 1 ? 'change' : 'changes'}${linkCount ? ` · ${linkCount} pending ${linkCount === 1 ? 'link' : 'links'}` : ''}`;

  return <>
    {action?.(<Button variant="secondary" icon={RefreshCw} disabled={!keys.length && !batch} onClick={show}>
      {active ? 'Metadata update in progress' : 'Update metadata'}
    </Button>)}
    {open && <Modal title="Update series metadata" wide className={!prepare ? 'w-[min(76rem,calc(100%-2rem))]' : undefined} onClose={close}>
      {(error || batch?.error && !prepare) && <p role="alert" className="my-1 text-sm text-danger">{error || batch?.error}</p>}
      {prepare ? <fieldset className="m-0 grid min-w-0 gap-2 border-0 p-0">
        <legend className="mb-2 font-semibold">Metadata sources <span className="ms-2 text-sm font-normal text-muted">{keys.length} selected series</span></legend>
        {!sources && !error && <p role="status" className="m-0 text-sm text-muted">Loading sources…</p>}
        {sources?.map(source => <SelectionCheckbox key={source.id} label={source.label} checked={allowed.includes(source.id)} showLabel
          onChange={() => setAllowed(ids => ids.includes(source.id) ? ids.filter(id => id !== source.id) : [...ids, source.id])}
          className="grid min-h-12 grid-cols-[auto_minmax(0,1fr)] items-center gap-x-3 gap-y-0.5 rounded-lg border border-line bg-inset px-3 py-2 hover:border-control">
          <span className="col-start-2 text-xs text-muted">{source.description}</span>
        </SelectionCheckbox>)}
      </fieldset> : batch && <>
        <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
          <p role="status" className="m-0 text-sm text-muted">{status}</p>
          {reviewCount > 0 && batch.state === 'ready' && <Button size="compact" variant={reviewOnly ? 'secondary' : 'ghost'}
            aria-pressed={reviewOnly} onClick={() => setReviewOnly(value => !value)}>Needs review ({reviewCount})</Button>}
        </div>
        {batch.rows.length > 0 && <MetadataComparison key={`${batch.id}/${reviewOnly}`} rootId={rootId} batch={batch} choices={choices} onChoose={setChoices}
          reviewOnly={reviewOnly} locked={batch.state !== 'ready' || sending} onSignedOut={onSignedOut}
          onMatch={(row, providerId) => void send(`/${batch.id}/series/${row.seriesKey}/anilist`, {providerId}, row.seriesKey)} />}
      </>}
      <ModalFooter>
        <Button variant="ghost" disabled={sending || batch?.state === 'applying' && !action} onClick={close}>Close</Button>
        {prepare ? <>
          <Button variant="secondary" disabled={!allowStart} onClick={() => start('all')}>Refresh all</Button>
          <Button disabled={!allowStart} onClick={() => start('missing')}>Fill in missing</Button>
        </> : batch && !active && <>
          <Button variant="secondary" icon={ArrowLeft} disabled={!keys.length || sending} onClick={() => { setError(''); setPrepare(true); }}>Sources</Button>
          {batch.state === 'ready' && <Button disabled={sending || pending.length === 0}
            onClick={() => void send(`/${batch.id}/apply`, {selections: pending})}>Apply updates</Button>}
        </>}
      </ModalFooter>
    </Modal>}
  </>;
}

function MetadataComparison({ rootId, batch, choices, onChoose, reviewOnly, locked, onSignedOut, onMatch }: {
  rootId: string; batch: Batch; choices: Choices; onChoose: (update: (previous: Choices) => Choices) => void;
  reviewOnly: boolean; locked: boolean; onSignedOut: () => void; onMatch: (row: Row, id: number | null) => void;
}) {
  const [expanded, setExpanded] = useState<{ title: string; value: string } | null>(null);
  const [page, setPage] = useState(0);
  const columns = [{id: currentValue, label: 'Current value'}, ...batch.sources];
  const rows = reviewOnly ? batch.rows.filter(row => row.fields.some(field => field.needsReview)) : batch.rows;
  const fieldsFor = (row: Row) => reviewOnly ? row.fields.filter(field => field.needsReview) : row.fields;
  const visible = rows.flatMap(row => fieldsFor(row).map(field => ({row, field})));
  const pageSize = 12;
  const lastPage = Math.max(0, Math.ceil(rows.length / pageSize) - 1);
  const pageNumber = Math.min(page, lastPage);
  const canMatch = batch.sources.some(source => source.canLink && source.id === 'anilist');

  function choose(source: string, updates: {row: Row; field: Field}[], clear = false) {
    onChoose(previous => {
      const next = {...previous};
      for (const {row, field} of updates) {
        next[row.seriesKey] = {...next[row.seriesKey], [field.key]: clear ? currentValue : source};
      }
      return next;
    });
  }

  return <>
    {lastPage > 0 && <nav aria-label="Metadata review pages" className="mb-2 flex flex-wrap items-center justify-end gap-2 text-sm">
      <span className="mr-auto text-muted">{pageNumber * pageSize + 1}–{Math.min((pageNumber + 1) * pageSize, rows.length)} of {rows.length} series</span>
      <Button size="compact" variant="secondary" disabled={pageNumber === 0} onClick={() => setPage(pageNumber - 1)}>Previous</Button>
      <Button size="compact" variant="secondary" disabled={pageNumber === lastPage} onClick={() => setPage(pageNumber + 1)}>Next</Button>
    </nav>}
    <div className="max-h-[58dvh] overflow-auto overscroll-contain rounded-lg border border-line" tabIndex={0} aria-label="Metadata comparison table">
      <table className="w-full table-fixed border-separate border-spacing-0 text-sm" style={{minWidth: `${9 + columns.length * 11}rem`}}>
        <thead className="sticky top-0 z-10 bg-elevated text-start">
          <tr>
            <th scope="col" className="w-36 border-b border-line px-3 py-2 text-start">Field</th>
            {columns.map(column => {
              const eligible = visible.filter(({field}) => column.id === currentValue || field.candidates[column.id]);
              const selected = eligible.filter(({row, field}) => selectedSource(choices, row, field) === column.id).length;
              const all = selected > 0 && selected === eligible.length;
              return <th key={column.id} scope="col" className="border-b border-s border-line px-2 text-start">
                <SelectionCheckbox label={column.label} showLabel checked={all ? true : selected ? 'mixed' : false}
                  disabled={locked || eligible.length === 0} onChange={() => choose(column.id, eligible, all && column.id !== currentValue)} />
              </th>;
            })}
          </tr>
        </thead>
        {rows.slice(pageNumber * pageSize, (pageNumber + 1) * pageSize).map(row => <tbody key={row.seriesKey}>
          <tr className="bg-nav-active/75">
            <th scope="rowgroup" colSpan={columns.length + 1} className="border-b border-line px-3 py-1.5 text-start">
              <div className="flex min-w-0 flex-wrap items-center justify-between gap-2">
                <div className="grid min-w-0 gap-0.5">
                  <strong className="wrap-anywhere">{row.title ?? 'Series unavailable'}</strong>
                  <span className="text-xs font-normal text-muted" role={row.status === 'failed' ? 'status' : undefined}>
                    {row.message ?? (row.status === 'updated' ? 'Updated' : row.fields.length ? `${row.fields.length} fields to compare` : 'No field differences')}
                  </span>
                </div>
                {canMatch && row.title && row.message !== 'This series shares metadata with another selected entry.' &&
                  <ReviewAniListMatch rootId={rootId} row={row} locked={locked} onSignedOut={onSignedOut} onPick={id => onMatch(row, id)} />}
              </div>
            </th>
          </tr>
          {fieldsFor(row).map(field => <tr key={field.key} className="bg-panel hover:bg-inset/70">
            <th scope="row" className="border-b border-line px-3 py-2 text-start align-top">
              {field.label}{field.needsReview && <span className="block text-xs font-normal text-warning">Needs review</span>}
            </th>
            {columns.map(column => {
              const value = column.id === currentValue ? field.current : field.candidates[column.id];
              const selected = selectedSource(choices, row, field) === column.id;
              return <td key={column.id} className={`border-b border-s border-line px-2 py-1 align-top ${selected ? 'bg-nav-active/45' : ''}`}>
                {value ? <div className="flex items-start gap-2">
                  <SelectionCheckbox label={`${row.title} · ${field.label} · ${column.label}`} checked={selected} disabled={locked}
                    onChange={() => choose(column.id, [{row, field}])} className="grid size-8 shrink-0 place-items-center" />
                  <div className="grid min-w-0 flex-1 gap-1 py-1">
                    {value.artwork ? <CoverPreview title={row.title ?? field.label} source={column.label} src={value.artwork.thumbnail}
                      largeSrc={value.artwork.large} className="h-16 w-11 rounded" />
                      : <span className="line-clamp-3 wrap-anywhere">{value.text ?? 'Empty'}</span>}
                    {!value.artwork && (value.text?.length ?? 0) > 100 && <Button variant="ghost" size="compact" className="justify-self-start px-1"
                      onClick={() => setExpanded({title: `${field.label} · ${column.label}`, value: value.text!})}>View full value</Button>}
                    {(value.text || value.artwork || value.origin.source === 'manual') && <ValueOrigin origin={value.origin} sources={batch.sources} />}
                  </div>
                </div> : <span className="block px-1 py-2 text-xs text-muted">Unavailable</span>}
              </td>;
            })}
          </tr>)}
        </tbody>)}
      </table>
    </div>
    {expanded && <Modal title={expanded.title} onClose={() => setExpanded(null)}>
      <p className="m-0 whitespace-pre-wrap wrap-anywhere">{expanded.value}</p>
    </Modal>}
  </>;
}

function ValueOrigin({ origin, sources }: { origin: Origin; sources: Source[] }) {
  const name = sources.find(source => source.id === origin.source)?.label ??
    ({anilist:'AniList', comicinfo:'ComicInfo', manual:'Manual', legacy:'Source unknown', automatic:'Automatic cover'} as Record<string, string>)[origin.source];
  const date = origin.observedAt ? new Date(origin.observedAt) : null;
  return <div className="text-xs text-muted wrap-anywhere">
    {origin.reference?.startsWith('https://anilist.co/manga/') ? <a className="text-accent-readable" href={origin.reference} target="_blank" rel="noreferrer">{name}</a>
      : <span title={origin.reference || undefined} className={origin.source === 'manual' ? 'text-warning' : ''}>{name}</span>}
    {date && <time className="block" dateTime={origin.observedAt} title={date.toLocaleString()}>{date.toLocaleDateString()}</time>}
    {origin.source === 'comicinfo' && origin.reference && <span className="block truncate" title={origin.reference}>{origin.reference}</span>}
  </div>;
}

function ReviewAniListMatch({ rootId, row, locked, onSignedOut, onPick }: {
  rootId: string; row: Row; locked: boolean; onSignedOut: () => void; onPick: (id: number | null) => void;
}) {
  const [matches, setMatches] = useState<Metadata[] | null>(null);
  const [loading, setLoading] = useState(false);
  const [search, setSearch] = useState(false);
  const url = `${ROOTS_URL}/${rootId}/series/${row.seriesKey}/metadata/search`;
  const title = row.title ?? '';
  function load() {
    if (matches || loading || !title) return;
    setLoading(true);
    void fetch(`${url}?${new URLSearchParams({title})}`).then(async response => {
      if (response.status === 401) return onSignedOut();
      if (response.ok) setMatches(await response.json() as Metadata[]);
    }).catch(() => {}).finally(() => setLoading(false));
  }
  function pick(candidate: Metadata) {
    if (candidate.providerId === null) return;
    setSearch(false);
    if (candidate.providerId !== row.link?.providerId) onPick(candidate.providerId);
  }
  return <div className="flex min-w-0 items-center gap-2 rounded-lg border border-line bg-panel px-1.5">
    {row.link?.artwork ? <CoverPreview title={row.link.title} source="AniList" src={row.link.artwork.thumbnail} largeSrc={row.link.artwork.large}
      className="h-9 w-6 rounded" /> : <Link2 className="size-4 shrink-0 text-muted" aria-hidden="true" />}
    <span className="grid min-w-0 text-xs font-normal">
      <strong className="max-w-48 truncate" title={row.link?.title}>{row.link?.title ?? 'Link AniList'}</strong>
      <span className="text-muted">{row.link?.pending ? 'Link on apply' : row.link ? 'Linked to AniList' : 'No match selected'}</span>
    </span>
    <AniListSuggestionMenu matches={matches ?? []} selected={matches?.findIndex(match => match.providerId === row.link?.providerId) ?? -1}
      disabled={locked} onOpen={load} loading={loading} onSelect={pick} onSearch={() => setSearch(true)} />
    {row.link?.pending && <Button icon={RotateCcw} variant="ghost" size="icon" aria-label="Undo match change" title="Undo match change"
      disabled={locked} onClick={() => onPick(null)} />}
    {search && <AniListMatchSearchDialog rootId={rootId} seriesKey={row.seriesKey} title={title} onSignedOut={onSignedOut}
      onClose={() => setSearch(false)} onPick={pick} />}
  </div>;
}
