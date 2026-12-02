import { useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { getCsrfToken } from './api';
import { PageControls, useInventoryPage } from './CatalogInventory';
import { ROOTS_URL, seriesReaderHref } from './library';
import { useToast } from './Toast';
import { ActionLink, Button, Modal, SearchField } from './ui';

type Chapter = {
  id: string; label: string; volume: string | null; edition: string | null; canonicalId: string;
  canonicalLabel: string; canonicalVolume: string | null; canonicalEdition: string | null;
  releases: number; completed: boolean | null;
};
type Props = { rootId: string; seriesKey: string; published?: boolean; version: string; onSignedOut: () => void };

function label(chapter: Pick<Chapter, 'label' | 'volume' | 'edition'>) {
  return [chapter.edition ?? 'Indexed', chapter.volume && `Vol. ${chapter.volume}`, chapter.label].filter(Boolean).join(' · ');
}

export function ChapterMappingEditor(props: Props) {
  const [open, setOpen] = useState(false);
  return <>
    <Button variant="secondary" onClick={() => setOpen(true)}>Chapter mappings</Button>
    {open && <ChapterMappingDialog {...props} onClose={() => setOpen(false)} />}
  </>;
}

export function ChapterMappingDialog({ rootId, seriesKey, published, version, onSignedOut, onClose }: Props & { onClose: () => void }) {
  const [revision, setRevision] = useState(0);
  const [reference, setReference] = useState<Chapter | null>(null);
  const [releases, setReleases] = useState<Chapter | null>(null);
  const [busy, setBusy] = useState(false);
  const notify = useToast();
  const path = `${ROOTS_URL}/${rootId}/series/${seriesKey}/chapter-model`;
  const query = { published: String(!!published) };
  const currentVersion = `${version}:${revision}`;

  async function save(source: Chapter, target: Chapter | null) {
    setBusy(true);
    try {
      const response = await fetch(path + '?' + new URLSearchParams(query), { method: 'PUT', headers: {
        'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken(),
      }, body: JSON.stringify({ referenceId: source.id, expectedId: source.canonicalId, canonicalId: target?.id ?? null }) });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const error = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(error?.message ?? 'Could not save the chapter mapping.');
      }
      setReference(null);
      setRevision(value => value + 1);
      notify('success', target ? 'Chapter mapping saved.' : 'Chapter mapping removed.');
    } catch (failure) {
      notify('error', failure instanceof Error ? failure.message : 'Could not save the chapter mapping.');
    } finally {
      setBusy(false);
    }
  }

  return <>
    <Modal title="Chapter mappings" wide onClose={onClose}>
      <p className="mb-3 text-sm text-muted">Review indexed and edition labels. Link only labels you’ve verified represent the same chapter.</p>
      <ChapterList path={path} published={published} version={currentVersion} onSignedOut={onSignedOut} render={chapter =>
        <div className="action-row justify-end">
          <Button variant="ghost" size="compact" onClick={() => setReleases(chapter)}>View releases</Button>
          <Button variant="secondary" size="compact" disabled={busy} onClick={() => setReference(chapter)}>Map chapter</Button>
          {chapter.canonicalId !== chapter.id && <Button variant="ghost" size="compact" disabled={busy}
            onClick={() => void save(chapter, null)}>Remove mapping</Button>}
        </div>} />
    </Modal>
    {reference && <Modal title="Map to the same chapter" wide onClose={() => { if (!busy) setReference(null); }}>
      <p className="mb-3 text-sm">Mapping {label(reference)}</p>
      <ChapterList path={path} published={published} version={currentVersion} onSignedOut={onSignedOut} render={chapter =>
        <Button variant="secondary" size="compact" disabled={busy || chapter.id === reference.id || chapter.id !== chapter.canonicalId}
          onClick={() => void save(reference, chapter)}>Use this chapter</Button>} />
    </Modal>}
    {releases && <MappedReleases url={`${path}/${releases.id}/releases?published=${!!published}`} chapter={releases}
      rootId={rootId} seriesKey={seriesKey} preview={published === false} onSignedOut={onSignedOut} onClose={() => setReleases(null)} />}
  </>;
}

function ChapterList({ path, published, version, onSignedOut, render }: {
  path: string; published?: boolean; version: string; onSignedOut: () => void;
  render: (chapter: Chapter) => ReactNode;
}) {
  const [search, setSearch] = useState('');
  const inventory = useInventoryPage<Chapter>(path, version, onSignedOut, { published: String(!!published), search });
  return <div className="grid gap-2">
    <SearchField aria-label="Find a chapter label" placeholder="Find a chapter label or edition" value={search} maxLength={80}
      onChange={event => { setSearch(event.target.value); inventory.setOffset(0); }} />
    {inventory.error && <p role="alert">Could not load chapter labels.</p>}
    {!inventory.page && !inventory.error && <p role="status">Loading chapter labels…</p>}
    {inventory.page?.total === 0 && <p className="m-0 text-sm text-muted">No chapter labels match.</p>}
    {inventory.page && <>
      <ul role="list" aria-label="Chapter labels" className="m-0 grid list-none gap-2 p-0">
        {inventory.page.items.map(chapter => <li key={chapter.id} className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-line p-2">
          <div className="min-w-0 text-sm wrap-anywhere">
            <strong>{label(chapter)}</strong>
            <p className="m-0 text-xs text-muted">{chapter.canonicalId !== chapter.id ?
              `Mapped to ${label({ label: chapter.canonicalLabel, volume: chapter.canonicalVolume, edition: chapter.canonicalEdition })}` :
              `${chapter.releases} indexed ${chapter.releases === 1 ? 'release' : 'releases'}`}
              {chapter.completed === true && ' · Read'}</p>
          </div>
          {render(chapter)}
        </li>)}
      </ul>
      <PageControls label="Chapter label pages" offset={inventory.offset} count={inventory.page.items.length}
        total={inventory.page.total} onChange={inventory.setOffset} />
    </>}
  </div>;
}

function MappedReleases({ url, chapter, rootId, seriesKey, preview, onSignedOut, onClose }: {
  url: string; chapter: Chapter; rootId: string; seriesKey: string; preview: boolean; onSignedOut: () => void; onClose: () => void;
}) {
  // This endpoint shares the regular chapter release contract.
  const [files, setFiles] = useState<{ contentId: string; relativePath: string; preferred: boolean }[] | null>(null);
  const [error, setError] = useState(false);
  useEffect(() => {
    const request = new AbortController();
    void fetch(url, { signal: request.signal }).then(async response => {
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const result = await response.json();
      if (!request.signal.aborted) setFiles(result);
    }).catch(() => { if (!request.signal.aborted) setError(true); });
    return () => request.abort();
  }, [onSignedOut, url]);
  return <Modal title={`Releases for ${chapter.label}`} onClose={onClose}>
    {!files && !error && <p role="status">Loading chapter releases…</p>}
    {error && <p role="alert">Could not load chapter releases.</p>}
    {files?.length === 0 && <p>No readable files are linked to this chapter.</p>}
    <ul role="list" className="m-0 grid list-none gap-2 p-0">
      {files?.map(file => <li key={file.contentId} className="flex flex-wrap items-center justify-between gap-2 wrap-anywhere">
        <span>{file.relativePath}{file.preferred && ' · Preferred'}</span>
        <ActionLink variant="secondary" href={seriesReaderHref(file.contentId, rootId, seriesKey, preview)}>Read file</ActionLink>
      </li>)}
    </ul>
  </Modal>;
}
