import { FolderPlus, RefreshCw, X } from 'lucide-react';
import { useEffect, useEffectEvent, useState, type ReactNode } from 'react';
import { getCsrfToken } from './api';
import { COLLECTIONS_URL, collectionRequest } from './CollectionControls';
import type { Collection } from './CollectionControls';
import { DeleteSelectionAction } from './DeleteSelection';
import { ROOTS_URL } from './library';
import { WebLink } from './navigation';
import { Select } from './Select';
import { InventorySelectionControls } from './InventorySelection';
import type { useInventorySelection } from './InventorySelection';
import { useToast } from './Toast';
import { Button, Modal, ModalFooter, StickyActionBar } from './ui';

type ActionProps = { rootId: string; keys: string[]; onSignedOut: () => void; onChanged: () => void };
type Mode = 'missing' | 'all';
type Change = { field: string; before: string | null; after: string | null; manual: boolean };
type Row = { seriesKey: string; title?: string; status: 'skipped' | 'failed' | 'ready' | 'unchanged' | 'updated'; changes: Change[]; message?: string };
type Batch = { id: string; mode: Mode; state: 'checking' | 'ready' | 'applying' | 'complete' | 'failed'; total: number; rows: Row[] };
const modes = [{ value: 'missing', label: 'Fill in missing' }, { value: 'all', label: 'Refresh all' }] as const;

export function LibrarySeriesActions({ rootId, selection, pageKeys, allowDeletion, onSignedOut, onChanged }: {
  rootId: string; selection: ReturnType<typeof useInventorySelection>; pageKeys: string[]; allowDeletion?: boolean;
  onSignedOut: () => void; onChanged: () => void;
}) {
  const [collectionKeys, setCollectionKeys] = useState<string[]>([]);
  const keys = [...selection.selected];
  return <>
    <MetadataRefreshAction rootId={rootId} keys={keys} visible={selection.enabled} onSignedOut={onSignedOut} onChanged={onChanged}
      action={metadata => selection.enabled && <StickyActionBar label="Library series actions" trailing={<>
        <InventorySelectionControls selection={selection} pageIds={pageKeys} keepMode />
        <Button variant="ghost" icon={X} onClick={selection.stop}>Exit selection</Button>
      </>}>
        {metadata}
        <Button variant="secondary" icon={FolderPlus} disabled={!keys.length} onClick={() => setCollectionKeys(keys)}>Add to collection</Button>
        {allowDeletion && <DeleteSelectionAction rootId={rootId} title="Delete selected series"
          selection={{ scope: 'library-series', ids: keys }} onSignedOut={onSignedOut}
          onChanged={allRemoved => { if (allRemoved) selection.clear(); onChanged(); }} />}
      </StickyActionBar>} />
    {!!collectionKeys.length && <AddToCollection rootId={rootId} keys={collectionKeys} onSignedOut={onSignedOut} onChanged={onChanged}
      onClose={() => setCollectionKeys([])} />}
  </>;
}

function AddToCollection({ rootId, keys, onSignedOut, onChanged, onClose }: ActionProps & { onClose: () => void }) {
  const [collections, setCollections] = useState<Collection[] | null>(null);
  const [selected, setSelected] = useState('choose');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const notify = useToast();
  useEffect(() => {
    const request = new AbortController();
    void fetch(COLLECTIONS_URL, { signal: request.signal }).then(async response => {
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const items = (await response.json() as Collection[]).filter(collection => collection.filters === null);
      if (request.signal.aborted) return;
      setCollections(items);
      if (items.length === 1) setSelected(items[0]!.id);
    }).catch(() => { if (!request.signal.aborted) setError('Could not load collections.'); });
    return () => request.abort();
  }, [onSignedOut]);

  async function add() {
    setBusy(true);
    setError('');
    try {
      await collectionRequest(`${COLLECTIONS_URL}/${selected}/membership/batch`, 'PUT', onSignedOut, { rootId, seriesKeys: keys });
      notify('success', `Added ${keys.length.toLocaleString()} selected series to the collection.`);
      onChanged();
      onClose();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not update the collection.');
    } finally {
      setBusy(false);
    }
  }

  return <Modal title="Add to collection" onClose={() => { if (!busy) onClose(); }}>
    {error && <p role="alert" className="m-0 text-danger">{error}</p>}
    {!collections && !error && <p role="status">Loading collections…</p>}
    {collections?.length === 0 && <p>Create a manual collection in <WebLink href="/collections">Collections</WebLink>.</p>}
    {!!collections?.length && <Select label="Collection" value={selected} disabled={busy}
      options={[{ value: 'choose', label: 'Choose a collection' }, ...collections.map(item => ({ value: item.id, label: item.name }))]}
      onChange={setSelected} />}
    <ModalFooter>
      <Button variant="secondary" onClick={onClose} disabled={busy}>Cancel</Button>
      <Button icon={FolderPlus} onClick={() => void add()} disabled={selected === 'choose' || busy}>{busy ? 'Adding…' : 'Add selected series'}</Button>
    </ModalFooter>
  </Modal>;
}

function MetadataRefreshAction({ rootId, keys, visible, onSignedOut, onChanged, action }: ActionProps & {
  visible: boolean; action: (button: ReactNode) => ReactNode;
}) {
  const url = `${ROOTS_URL}/${rootId}/metadata-refresh`;
  const [batch, setBatch] = useState<Batch | null>(null);
  const [mode, setMode] = useState<Mode>('missing');
  const [open, setOpen] = useState(false);
  const [prepare, setPrepare] = useState(true);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState('');
  const notify = useToast();
  const active = batch?.state === 'checking' || batch?.state === 'applying';
  const ready = batch?.rows.filter(row => row.status === 'ready').length ?? 0;
  const updated = batch?.rows.filter(row => row.status === 'updated').length ?? 0;
  const changes = batch?.rows.filter(row => row.changes.length > 0) ?? [];
  const checked = batch?.rows.length ?? 0;
  const skipped = batch?.rows.filter(row => row.status === 'skipped').length ?? 0;
  const failed = batch?.rows.filter(row => row.status === 'failed').length ?? 0;
  const refreshDone = useEffectEvent((status: Batch) => {
    const count = status.rows.filter(row => row.status === 'updated').length;
    const errors = status.rows.filter(row => row.status === 'failed').length;
    if (count > 0) onChanged();
    if (status.state === 'failed' || errors > 0) notify('error',
      `${count.toLocaleString()} series updated. Open Update metadata to review errors.`);
    else if (count > 0) notify('success', `Updated metadata for ${count.toLocaleString()} series.`);
  });

  useEffect(() => {
    if ((!visible && !active) || sending) return;
    const request = new AbortController();
    let timer: number | undefined;
    async function poll() {
      try {
        const response = await fetch(url, { signal: request.signal, cache: 'no-store' });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        const status = response.status === 204 ? null : await response.json() as Batch;
        if (request.signal.aborted) return;
        setBatch(status);
        if (batch?.state === 'applying' && (status?.state === 'complete' || status?.state === 'failed')) refreshDone(status);
        if (status?.state === 'checking' || status?.state === 'applying') {
          setPrepare(false);
          timer = window.setTimeout(poll, 1250);
        }
      } catch {
        if (!request.signal.aborted) timer = window.setTimeout(poll, 3000);
      }
    }
    void poll();
    return () => { request.abort(); window.clearTimeout(timer); };
  }, [url, visible, active, batch?.state, sending, onSignedOut]);

  async function send(path: string, data?: object) {
    setSending(true);
    setError('');
    try {
      const response = await fetch(url + path, { method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() },
        body: data ? JSON.stringify(data) : undefined });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const issue = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(issue?.message ?? 'Could not update library metadata.');
      }
      setBatch(await response.json() as Batch);
      setPrepare(false);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not update library metadata.');
    } finally {
      setSending(false);
    }
  }

  function show() {
    setPrepare(!batch || batch.state === 'complete' && !batch.rows.some(row => row.status === 'failed') && keys.length > 0);
    setError('');
    setOpen(true);
  }

  return <>
    {action(<Button variant="secondary" icon={RefreshCw} disabled={!keys.length && !batch} onClick={show}>
      {active ? 'Metadata update in progress' : 'Update metadata'}
    </Button>)}
    {open && <Modal title="Update series metadata" wide onClose={() => { if (!sending) setOpen(false); }}>
      {error && <p role="alert" className="m-0 text-danger">{error}</p>}
      {prepare ? <>
        <p className="m-0">{keys.length.toLocaleString()} selected series</p>
        <Select label="Update mode" value={mode} options={modes} onChange={setMode} disabled={sending} />
        <p className="m-0 text-sm text-muted">{mode === 'missing'
          ? 'Fill blank fields using each series’ linked provider.'
          : 'Refresh fields supplied by the provider. Review replacements of existing values before applying.'}</p>
      </> : batch && <>
        <p role="status" className="m-0">
          {batch.state === 'checking' ? `Checked ${checked.toLocaleString()} of ${batch.total.toLocaleString()} series…`
            : batch.state === 'applying' ? `Applying metadata changes · ${updated.toLocaleString()} updated…`
            : batch.state === 'failed' ? 'The metadata batch stopped. Prepare a new preview to continue.'
            : batch.state === 'complete' ? `${updated.toLocaleString()} updated · ${failed.toLocaleString()} failed · ${skipped.toLocaleString()} skipped`
            : `${ready.toLocaleString()} with changes · ${(checked - ready - skipped - failed).toLocaleString()} unchanged · ${skipped.toLocaleString()} skipped · ${failed.toLocaleString()} failed`}
        </p>
        <div className="grid max-h-[55dvh] gap-2 overflow-auto" aria-label="Metadata results">
          {changes.map(row => <details key={row.seriesKey} className="surface rounded-lg p-3">
            <summary className="cursor-pointer font-medium">
              {row.title ?? row.seriesKey} · {row.status === 'updated' ? 'Updated' : row.status === 'failed' ? 'Failed' : `${row.changes.length} changes`}
              {row.status === 'ready' && row.changes.some(item => item.manual) && <span className="text-warning"> · Replaces manual values</span>}
            </summary>
            <dl className="mb-0 grid gap-2 text-sm">
              {row.changes.map(change => <div key={change.field}>
                <dt className="font-medium">{change.field}{change.manual && <span className="text-warning"> · Manual value</span>}</dt>
                {(change.before || change.after) && <dd className="m-0 text-muted wrap-anywhere">{change.before ?? 'Empty'} → {change.after ?? 'Empty'}</dd>}
              </div>)}
            </dl>
          </details>)}
          {batch.rows.filter(row => row.message).map(row => <p key={row.seriesKey} className="m-0 text-sm text-muted wrap-anywhere">
            <strong>{row.title ?? row.seriesKey}</strong> · {row.message}
          </p>)}
        </div>
      </>}
      <ModalFooter>
        <Button variant="secondary" disabled={sending} onClick={() => setOpen(false)}>Close</Button>
        {!prepare && batch && !active && keys.length > 0 && <Button variant="secondary" disabled={sending} onClick={() => setPrepare(true)}>New preview</Button>}
        {prepare && <Button disabled={sending || active || !keys.length}
          onClick={() => void send('', { mode, seriesKeys: keys })}>Preview updates</Button>}
        {!prepare && batch?.state === 'ready' && ready > 0 && <Button disabled={sending}
          onClick={() => void send(`/${batch.id}/apply`)}>Apply updates</Button>}
      </ModalFooter>
    </Modal>}
  </>;
}
