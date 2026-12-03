import { Archive, ArrowLeft, Check, ScanSearch } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { PageControls } from './CatalogInventory';
import { DuplicateBatch, MAX_MARKED_FILES } from './DuplicateBatch';
import type { DuplicateScope } from './DuplicateBatch';
import { DuplicateFileEvidence } from './DuplicateFileEvidence';
import { byteGroups, chapterCoverage, coverageTitle, fileColors, fileName } from './duplicateCoverage';
import type { CoverageFile } from './duplicateCoverage';
import { duplicateCoverageHref, duplicateToolsHref } from './library';
import type { SeriesLocation } from './library';
import { usePageOffset } from './PageSize';
import { ActionLink, Button, SectionHeader } from './ui';
import { navigate } from './navigation';

export const duplicatesUrl = '/api/file-operations/duplicates';
type GroupFile = CoverageFile;
type Compared = { candidate: GroupFile; canQuarantineCandidate: boolean; candidateQuarantineReason: string };
type FileReview = { source: GroupFile; comparisons: Compared[] };
type ReviewProps = SeriesLocation & { version: string; onChanged: () => void; onSignedOut: () => void };

function groupBy<Item, Key>(items: Item[], key: (item: Item) => Key) {
  const groups = new Map<Key, Item[]>();
  for (const item of items) {
    const id = key(item);
    const group = groups.get(id);
    if (group) group.push(item);
    else groups.set(id, [item]);
  }
  return groups;
}

function relationships(files: GroupFile[]) {
  const labels = new Map<string, string[]>();
  function assign(group: CoverageFile[], label: string) {
    for (const { fileId } of group) {
      const prior = labels.get(fileId) ?? [];
      labels.set(fileId, [...prior, label]);
    }
  }
  byteGroups(files).forEach((group, index) => assign(group, `Matching indexed hashes · Group ${index + 1}`));

  const folders = groupBy(files, file => `${file.rootId}/${file.seriesKey}`);
  for (const local of folders.values()) {
    const chapters = chapterCoverage(local, []);
    for (const cell of chapters) {
      if (cell.files.length > 1) assign(cell.files, coverageTitle(cell));
    }
    for (const [number, byNumber] of groupBy(chapters, chapter => chapter.chapter)) {
      if (byNumber.length < 2 || !byNumber.some(chapter => chapter.volume === null)) continue;
      const overlap = [...new Map(byNumber.flatMap(chapter => chapter.files).map(file => [file.fileId, file])).values()];
      if (overlap.length > 1) assign(overlap, `Possible overlap · Chapter ${number}`);
    }
    for (const [volume, group] of groupBy(local.filter(file => file.volumeArchive && file.volume), file => file.volume)) {
      if (group.length > 1 && group.some(file => !file.chapters.length)) assign(group, `Volume ${volume}`);
    }
  }
  return labels;
}

async function readDuplicate<T>(url: string, onSignedOut: () => void, signal?: AbortSignal): Promise<T> {
  const response = await fetch(url, { signal });
  if (response.status === 401) onSignedOut();
  if (!response.ok) throw new Error('Could not load duplicate evidence. Try again.');
  return response.json();
}

export function DuplicateGroup({ rootId, seriesKey, fileId, kind, status, version, onChanged, onSignedOut }: ReviewProps & {
  fileId?: string; kind?: string; status?: string;
}) {
  const [files, setFiles] = useState<GroupFile[] | null>(null);
  const [selected, setSelected] = useState<string[]>([]);
  const [comparison, setComparison] = useState<string[] | null>(null);
  const { offset, setOffset, pageSize } = usePageOffset();
  const [retry, setRetry] = useState(0);
  const [error, setError] = useState('');
  const query = new URLSearchParams({ ...(kind && { kind }), ...(status && { status }) }).toString();
  const url = fileId ? `${duplicatesUrl}/${rootId}/${fileId}` : `${duplicatesUrl}/${rootId}/series/${seriesKey}/group?${query}`;

  useEffect(() => {
    const request = new AbortController();
    setError('');
    void (async () => {
      const result = await readDuplicate<GroupFile[] | FileReview>(url, onSignedOut, request.signal);
      if (request.signal.aborted) return;
      const loaded = Array.isArray(result) ? result : [result.source, ...result.comparisons.map(match => match.candidate)];
      setFiles(loaded);
      const ids = new Set(loaded.map(file => file.fileId));
      setSelected(current => current.filter(id => ids.has(id)));
      setOffset(current => Math.min(current, Math.max(0, Math.floor((loaded.length - 1) / pageSize) * pageSize)));
    })().catch(reason => { if (!request.signal.aborted) setError(reason.message); });
    return () => request.abort();
  }, [url, retry, version, onSignedOut, pageSize, setOffset]);

  const labels = useMemo(() => relationships(files ?? []), [files]);

  function refresh() {
    if (fileId) navigate(duplicateToolsHref({ rootId, seriesKey }));
    setSelected([]);
    setComparison(null);
    setFiles(null);
    setRetry(value => value + 1);
    onChanged();
  }

  if (error) return <div className="action-row surface p-4">
    <span role="alert" className="text-danger">{error}</span>
    <Button variant="secondary" onClick={() => setRetry(value => value + 1)}>Retry</Button>
  </div>;
  if (!files) return <p role="status">Loading duplicate candidates…</p>;

  if (fileId || comparison) {
    const snapshot = comparison && new Set(comparison);
    return <DuplicateGroupComparison rootId={rootId} seriesKey={seriesKey} version={version} onSignedOut={onSignedOut}
      files={snapshot ? files.filter(file => snapshot.has(file.fileId)) : files} onChanged={refresh}
      onBack={() => {
        if (fileId) navigate(duplicateToolsHref({ rootId, seriesKey }));
        else setComparison(null);
      }} />;
  }

  const page = files.slice(offset, offset + pageSize);
  return <section aria-label="Candidate files" className="surface grid min-w-0 gap-3 p-4">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <div>
        <SectionHeader title="Candidate files" />
        <p className="m-0 mt-1 text-sm text-muted">{files.length.toLocaleString()} {files.length === 1 ? 'file' : 'files'}</p>
      </div>
      <div className="action-row">
        {selected.length > 0 && <Button variant="ghost" onClick={() => setSelected([])}>Clear selection</Button>}
        {files.length > 1 && <Button icon={ScanSearch} disabled={selected.length === 1}
          onClick={() => setComparison(selected.length ? selected : files.map(file => file.fileId))}>
          {selected.length ? `Compare selected (${selected.length})` : `Compare all files (${files.length})`}
        </Button>}
      </div>
    </div>
    {!page.length && <p className="m-0 text-muted">No duplicate candidates in this series match the current filters.</p>}
    <ul className="m-0 list-none divide-y divide-line p-0" role="list">
      {page.map(file => <li key={file.fileId}>
        <label className="flex min-h-11 items-start gap-3 py-2.5 text-sm">
          <input type="checkbox" className="mt-1 min-h-0 shrink-0 p-0" checked={selected.includes(file.fileId)}
            aria-label={`Select ${file.fullPath}`}
            onChange={event => setSelected(current => event.target.checked ? [...current, file.fileId] : current.filter(id => id !== file.fileId))} />
          <span className="min-w-0 wrap-anywhere">
            <code>{file.fullPath}</code>
            <span className="mt-1 block text-muted">{labels.get(file.fileId)?.join(' · ')}</span>
          </span>
        </label>
      </li>)}
    </ul>
    <PageControls label="Candidate file pages" offset={offset} count={page.length} total={files.length} onChange={setOffset} />
  </section>;
}

type Decision = { kind: 'keep' } | { kind: 'quarantine'; keepId: string };

function DuplicateGroupComparison({ files, rootId, seriesKey, version, onBack, onChanged, onSignedOut }: ReviewProps & {
  files: GroupFile[]; onBack: () => void;
}) {
  const [decisions, setDecisions] = useState<Record<string, Decision>>({});
  const [verified, setVerified] = useState<Record<string, Compared[]>>({});
  const [checking, setChecking] = useState('');
  const [error, setError] = useState('');
  const [batch, setBatch] = useState<DuplicateScope | null>(null);
  const labels = useMemo(() => relationships(files), [files]);
  const colors = useMemo(() => fileColors(files, 'chapter'), [files]);
  const positions = new Map(files.map(file => [file.fileId, file]));
  const exactByFile = new Map(byteGroups(files).flatMap(group => group.map(file => [file.fileId, group] as const)));

  function availableKeep(file: GroupFile) {
    return exactByFile.get(file.fileId)?.find(keep => decisions[keep.fileId]?.kind === 'keep' &&
      verified[keep.fileId]?.some(match => match.candidate.fileId === file.fileId && match.canQuarantineCandidate));
  }

  function reason(file: GroupFile) {
    if (file.quarantineBlock) return file.quarantineBlock;
    const matches = exactByFile.get(file.fileId);
    if (!matches) return 'Quarantine requires another copy with matching indexed bytes in this comparison.';
    const keepers = matches.filter(keep => keep.fileId !== file.fileId && decisions[keep.fileId]?.kind === 'keep');
    const match = keepers.flatMap(keep => verified[keep.fileId] ?? []).find(item => item.candidate.fileId === file.fileId);
    return match?.candidateQuarantineReason ?? 'Choose a matching copy to keep.';
  }

  function clear(fileId: string) {
    setDecisions(current => Object.fromEntries(Object.entries(current).filter(([id, choice]) =>
      id !== fileId && (choice.kind !== 'quarantine' || choice.keepId !== fileId))));
  }

  async function chooseKeep(file: GroupFile) {
    setChecking(file.fileId);
    setError('');
    try {
      const review = await readDuplicate<FileReview>(`${duplicatesUrl}/${file.rootId}/${file.fileId}`, onSignedOut);
      setVerified(current => ({ ...current, [file.fileId]: review.comparisons }));
      setDecisions(current => ({ ...current, [file.fileId]: { kind: 'keep' } }));
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not verify matches for this file.');
    } finally {
      setChecking('');
    }
  }

  const pairs = files.flatMap(source => {
    const choice = decisions[source.fileId];
    const keep = choice?.kind === 'quarantine' ? positions.get(choice.keepId) : undefined;
    return keep ? [{ source, keep }] : [];
  });
  const notes = new Map(files.map(file => {
    const choice = decisions[file.fileId];
    const relationship = labels.get(file.fileId)?.join(' · ') ?? 'No matching group in this selection.';
    const status = choice?.kind === 'keep' ? 'Marked to keep.' :
      choice?.kind === 'quarantine' ? `Marked for quarantine. Keep ${positions.get(choice.keepId)?.fullPath}.` : '';
    return [file.fileId, [relationship, status, !availableKeep(file) && choice?.kind !== 'keep' ? reason(file) : ''].filter(Boolean).join(' · ')];
  }));

  return <section aria-label="File comparison" className="surface grid min-w-0 gap-4 p-4 sm:p-5">
    <header className="flex flex-wrap items-start justify-between gap-2">
      <div>
        <SectionHeader title="Compare duplicate files" />
        <p className="m-0 mt-1 text-sm text-muted">{files.length.toLocaleString()} {files.length === 1 ? 'file' : 'files'}</p>
      </div>
      <div className="action-row">
        <Button variant="ghost" icon={ArrowLeft} onClick={onBack}>Back to candidate files</Button>
        <ActionLink variant="secondary" href={duplicateCoverageHref({ rootId, seriesKey })}>View full series coverage</ActionLink>
      </div>
    </header>
    {error && <p role="alert" className="m-0 text-danger">{error}</p>}
    {files.length > 1 && <div className="action-row justify-end border-b border-line pb-3">
      <span className="mr-auto text-sm text-muted" aria-live="polite">
        {pairs.length ? `${pairs.length} marked for quarantine` : 'Mark a copy to keep, then select the copies to quarantine.'}
      </span>
      <Button icon={Archive} disabled={!pairs.length || !!checking}
        onClick={() => setBatch({ kind: 'copies', pairs, explicit: true })}>Review quarantine{pairs.length ? ` (${pairs.length})` : ''}</Button>
    </div>}
    <DuplicateFileEvidence files={files} colors={colors} notes={notes} version={version} onSignedOut={onSignedOut}
      fileActions={file => {
        const choice = decisions[file.fileId];
        const keep = availableKeep(file);
        const retainingCopies = pairs.some(pair => pair.keep.fileId === file.fileId);
        return files.length > 1 && <>
          <Button size="compact" variant={choice?.kind === 'keep' ? 'primary' : 'secondary'} icon={Check}
            aria-pressed={choice?.kind === 'keep'} disabled={!!checking || retainingCopies}
            onClick={() => choice?.kind === 'keep' ? clear(file.fileId) : void chooseKeep(file)}>
            {checking === file.fileId ? 'Checking…' : 'Keep'}
          </Button>
          <Button size="compact" variant={choice?.kind === 'quarantine' ? 'primary' : 'secondary'} icon={Archive}
            aria-pressed={choice?.kind === 'quarantine'} disabled={!!checking || retainingCopies || (!keep && choice?.kind !== 'quarantine') ||
              (pairs.length >= MAX_MARKED_FILES && choice?.kind !== 'quarantine')}
            onClick={() => {
              if (choice?.kind === 'quarantine') clear(file.fileId);
              else if (keep) setDecisions(current => ({ ...current, [file.fileId]: { kind: 'quarantine', keepId: keep.fileId } }));
            }}>Quarantine</Button>
        </>;
      }} />
    {batch && <DuplicateBatch scope={batch} files={files} chapters={[]} colors={colors} version={version} rootId={rootId}
      canReview onClose={() => setBatch(null)} onChanged={onChanged} onSignedOut={onSignedOut} />}
  </section>;
}
