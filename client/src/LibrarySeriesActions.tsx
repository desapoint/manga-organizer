import { FolderPlus, X } from 'lucide-react';
import { useEffect, useState } from 'react';
import { COLLECTIONS_URL, collectionRequest } from './CollectionControls';
import type { Collection } from './CollectionControls';
import { DeleteSelectionAction } from './DeleteSelection';
import { MetadataRefreshAction } from './LibraryMetadataReview';
import { WebLink } from './navigation';
import { Select } from './Select';
import { InventorySelectionControls } from './InventorySelection';
import type { useInventorySelection } from './InventorySelection';
import { useToast } from './Toast';
import { Button, Modal, ModalFooter, StickyActionBar } from './ui';

type ActionProps = { rootId: string; keys: string[]; onSignedOut: () => void; onChanged: () => void };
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
