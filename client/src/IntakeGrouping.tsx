import { Group } from 'lucide-react';
import { useEffect, useId, useState } from 'react';
import type { FormEvent } from 'react';
import { getCsrfToken } from './api';
import type { Series } from './CatalogInventory';
import { SelectionCheckbox } from './InventorySelection';
import { ROOTS_URL } from './library';
import { Select } from './Select';
import { draftForTags, SeriesTagFields, tagsFromDraft } from './SeriesTags';
import { useToast } from './Toast';
import { Button, Modal, ModalFooter } from './ui';

const kinds = [{ value: 'manga', label: 'Manga' }, { value: 'doujin', label: 'Doujin' }] as const;

type IntakeChange = {
  id: number; kind: 'group' | 'split'; label: string; fileCount: number;
  state: 'queued' | 'complete' | 'review'; problem: string | null;
};

export function IntakeChanges({ rootId, version, onSignedOut }: {
  rootId: string; version: string; onSignedOut: () => void;
}) {
  const [changes, setChanges] = useState<IntakeChange[]>([]);
  const [pending, setPending] = useState<number>();
  const [retry, setRetry] = useState(0);
  const [failed, setFailed] = useState(false);
  const notify = useToast();
  const heading = useId();
  const url = ROOTS_URL + '/' + rootId + '/intake-changes';

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      const response = await fetch(url, { signal: request.signal });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const result = await response.json() as IntakeChange[];
      if (!request.signal.aborted) {
        setChanges(result);
        setFailed(false);
      }
    }
    void load().catch(() => { if (!request.signal.aborted) setFailed(true); });
    return () => request.abort();
  }, [url, version, retry, onSignedOut]);

  async function dismiss(change: IntakeChange) {
    setPending(change.id);
    try {
      const response = await fetch(`${url}/${change.id}?state=${change.state}`, {
        method: 'DELETE', headers: { 'X-CSRF-Token': await getCsrfToken() },
      });
      if (response.status === 401) return onSignedOut();
      if (response.status === 409) {
        setRetry(value => value + 1);
        notify('info', 'This Import change already moved to a different status.');
        return;
      }
      if (!response.ok) throw new Error();
      setChanges(current => current.filter(item => item.id !== change.id));
      setRetry(value => value + 1);
    } catch {
      notify('error', 'Could not update the queued Import changes.');
    } finally {
      setPending(undefined);
    }
  }

  if (!changes.length && !failed) return null;
  return <section className="surface grid gap-2 p-3" aria-labelledby={heading}>
    <h3 id={heading} className="m-0 text-sm font-semibold">Queued Import changes</h3>
    {failed && <p role="alert" className="action-row m-0 text-sm">Could not load queued changes.
      <Button variant="secondary" size="compact" onClick={() => setRetry(value => value + 1)}>Retry</Button>
    </p>}
    <ul className="m-0 grid list-none divide-y divide-line p-0" aria-live="polite">
      {changes.map(change => {
        const action = change.kind === 'group' ? 'Grouping' : 'Split';
        const status = change.state === 'queued' ? 'Waiting for the next successful scan'
          : change.state === 'complete' ? 'Applied' : 'Needs review';
        return <li key={change.id} className="flex flex-wrap items-center justify-between gap-2 py-2 text-sm">
          <div className="min-w-0 wrap-anywhere">
            <strong>{action} · {change.fileCount} {change.fileCount === 1 ? 'file' : 'files'}{change.label && ` · ${change.label}`}</strong>
            <p className="m-0 text-muted">{status}</p>
            {change.problem && <p className="m-0 text-danger">{change.problem} Review the selection to submit it again.</p>}
          </div>
          <Button variant="secondary" size="compact" disabled={pending !== undefined} onClick={() => void dismiss(change)}>
            {change.state === 'queued' ? 'Cancel' : 'Dismiss'}
          </Button>
        </li>;
      })}
    </ul>
  </section>;
}

export function IntakeGroupingDialog({ rootId, series, pendingTargets, onClose, onSaved, onSignedOut }: {
  rootId: string;
  series: Series[];
  pendingTargets: Series[];
  onClose: () => void;
  onSaved: () => void;
  onSignedOut: () => void;
}) {
  const formId = useId();
  const [title, setTitle] = useState('');
  const [kind, setKind] = useState<'manga' | 'doujin'>('manga');
  const [confirm, setConfirm] = useState(false);
  const [tags, setTags] = useState(() => draftForTags([]));
  const [busy, setBusy] = useState(false);
  const notify = useToast();
  const saved = series.filter(item => item.hasMetadata);
  const [pendingTargetKey, setPendingTargetKey] = useState(pendingTargets[0]?.key ?? 'new');
  const pendingTarget = saved.length === 0 ? pendingTargets.find(item => item.key === pendingTargetKey) : undefined;
  const target = saved.length === 1 ? saved[0] : pendingTarget;
  const pendingMatch = pendingTarget?.aniList;
  const reviewed = series.flatMap(item => (item.reviewFiles ?? []).map(file => ({ ...file, seriesKey: item.key })));
  const canReview = series.every(item => item.fileCount > 0 && item.reviewFiles?.length === item.fileCount);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    try {
      const manualTags = confirm && !target ? tagsFromDraft(tags) : [];
      const response = await fetch(ROOTS_URL + '/' + rootId + '/group-series', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() },
        body: JSON.stringify({ seriesKeys: series.map(item => item.key), reviewFiles: reviewed, title: title.trim(), kind,
          targetSeriesKey: target?.key, confirm: confirm && !pendingTarget,
          pendingMatch: pendingMatch ? { revision: pendingMatch.revision, providerId: pendingMatch.metadata.providerId } : undefined,
          tags: manualTags.length > 0 ? manualTags : undefined }),
      });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const failure = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(failure?.message ?? 'Could not group these entries.');
      }
      if (response.status === 202) notify('info', `Grouping queued · ${reviewed.length} files.`);
      else notify('success', 'Selected entries grouped.');
      onSaved();
    } catch (reason) {
      notify('error', reason instanceof Error ? reason.message : 'Could not group these entries.');
    } finally {
      setBusy(false);
    }
  }

  return <Modal title="Group selected entries" onClose={() => { if (!busy) onClose(); }}>
    <form id={formId} className="grid min-w-0 gap-3" onSubmit={submit}>
      <p className="m-0 text-sm text-muted">Group {reviewed.length} reviewed files in the selected entries.</p>
      {!canReview && <p role="alert" className="m-0 text-sm text-danger">Verify the selected files in a scan before grouping them.</p>}
      <ul aria-label="Selected entries" className="m-0 rounded-lg border border-line px-6 py-2 text-sm text-muted">
        {series.map(item => <li key={item.key} className="wrap-anywhere">
          {item.title} · {item.fileCount} {item.fileCount === 1 ? 'file' : 'files'}
        </li>)}
      </ul>
      {saved.length > 1 ? <p role="alert" className="m-0 text-sm text-danger">
        This selection has multiple saved associations. Select at most one saved series as the destination.
      </p> : <>
        {saved.length === 0 && pendingTargets.length > 0 && <Select label="Group into"
          value={pendingTargetKey} onChange={setPendingTargetKey}
          options={[...pendingTargets.map(item => ({ value: item.key, label: item.title })), { value: 'new', label: 'Create a new group' }]} />}
        {target ? <p className="m-0 text-sm">Add the selected files to <strong>{target.title}</strong>.</p> :
          <label className="grid gap-1">Series title<input required maxLength={300} value={title} onChange={event => setTitle(event.target.value)} /></label>}
        {pendingMatch ? <p className="m-0 text-sm text-muted">
          <strong>{pendingMatch.metadata.title}</strong> will stay selected for confirmation on the Import list.
        </p> : <SelectionCheckbox label={target ? 'Confirm the selected files for this series' : 'Confirm with manual metadata'}
          checked={confirm} disabled={busy} showLabel onChange={() => setConfirm(!confirm)} />}
        {confirm && !target && <>
          <Select label="Publication type" value={kind} onChange={setKind} options={kinds} />
          <SeriesTagFields draft={tags} onChange={setTags} disabled={busy} />
        </>}
        {!target && <p className="m-0 text-sm text-muted">You can link the grouped series to AniList from its Import row.</p>}
        <ModalFooter>
          <Button type="submit" form={formId} icon={Group} disabled={busy || !canReview || (!target && !title.trim())}>
            {busy ? 'Grouping…' : 'Group selected'}
          </Button>
        </ModalFooter>
      </>}
    </form>
  </Modal>;
}
