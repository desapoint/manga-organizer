import { Check, ExternalLink, ImageIcon, Link2 } from 'lucide-react';
import { useState } from 'react';
import { AniListComparison } from './AniListComparison';
import { getCsrfToken } from './api';
import type { Series } from './CatalogInventory';
import { linkedSeriesAction } from './library';
import { ProviderCoverPreview } from './SeriesCover';
import { coverForMatch, saveSeriesCoverPreference, seriesCoverUrl } from './SeriesCoverPicker';
import type { CoverChoice, CoverDraftProps } from './SeriesCoverPicker';
import { AniListSearchAction, MetadataDescription, MetadataStatus, publicationType } from './SeriesInfo';
import type { Metadata } from './SeriesInfo';
import { useToast } from './Toast';
import { ActionLink, Button, Modal } from './ui';

export type IntakeAniListMatch = { metadata: Metadata; revision: string | null; close: boolean };
type Props = { series: Series; onSignedOut: () => void; onSaved: () => void };

export function hasIntakeSuggestion(series: Series) {
  return !!(series.aniList?.revision && series.aniList.metadata.providerId);
}

async function confirmMatch(series: Series, onSignedOut: () => void, token: string, coverDraft?: CoverChoice) {
  const match = series.aniList;
  if (!match?.revision || !match.metadata.providerId) return null;
  const response = await fetch(`/api/metadata-suggestions/${series.rootId}/${series.key}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': token },
    body: JSON.stringify({ revision: match.revision, providerId: match.metadata.providerId, reviewFiles: series.reviewFiles, cover: coverForMatch(coverDraft, match.metadata.providerId) }),
  });
  if (response.status === 401) {
    onSignedOut();
    return null;
  }
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { message?: string } | null;
    throw new Error(problem?.message ?? 'Could not confirm this match.');
  }
  return await response.json() as Metadata;
}

export function IntakeSeriesMatch({ series, onSignedOut, onSaved, disabled = false, ...draft }: Props & CoverDraftProps & { disabled?: boolean }) {
  const match = series.aniList;
  const metadata = match?.metadata;
  const [details, setDetails] = useState<Series | null>(null);
  const [busy, setBusy] = useState(false);
  const [assigning, setAssigning] = useState(false);
  const notify = useToast();
  const saving = busy || assigning;

  async function apply(review: Series, cover = draft.coverDraft) {
    setBusy(true);
    try {
      const saved = await confirmMatch(review, onSignedOut, await getCsrfToken(), cover);
      if (saved) {
        setDetails(null);
        draft.onCoverDraftChange?.(undefined);
        notify('success', `Linked ${saved.title} to AniList.`, linkedSeriesAction(review.rootId, review.key));
        onSaved();
      }
    } catch (reason) {
      notify('error', reason instanceof Error ? reason.message : 'Could not confirm this match.');
    } finally {
      setBusy(false);
    }
  }

  return <>
    <div className="intake-series-match flex min-w-0 items-center">
      {metadata ? <div className="flex min-w-0 w-full items-center gap-2 px-1">
        <ProviderCoverPreview title={metadata.title} src={metadata.providerDetails?.coverUrl ?? undefined}
          largeSrc={metadata.providerDetails?.coverLargeUrl ?? undefined} className="intake-series-thumbnail shrink-0" />
        <button type="button" onClick={() => setDetails(series)} aria-label={`AniList details for ${metadata.title}`}
        title={metadata.title} disabled={saving || disabled}
        className="flex flex-1 min-w-0 cursor-pointer items-center gap-2 rounded-lg border-0 bg-transparent px-1 py-1 text-start text-ink
          enabled:hover:bg-nav-hover disabled:cursor-default">
        <span className="min-w-0">
          <strong className="block truncate text-sm">{metadata.title}</strong>
          <span className="block truncate text-xs text-muted">{match.revision ? match.close ? 'Close AniList match' : 'AniList suggestion' : 'Linked to AniList'}
            {metadata.providerDetails?.format?.toUpperCase() === 'NOVEL' && ` · ${publicationType(metadata)}`}</span>
        </span>
      </button></div> : series.lookupQueued && <span className="truncate px-1 text-xs text-muted">AniList lookup queued</span>}
    </div>
    <div className="intake-series-confirm grid min-w-0 justify-items-end">
      {(match?.revision || saving) && <Button icon={Check} variant="secondary" className="w-full max-w-39 px-2"
        disabled={saving || disabled} aria-busy={saving} onClick={() => void apply(series)}>
        <span className="truncate">{saving ? 'Linking…' : 'Confirm match'}</span>
      </Button>}
    </div>
    <div className="intake-series-search">
      <AniListSearchAction {...draft} rootId={series.rootId} seriesKey={series.key} title={series.title} lookupTitle={series.lookupTitle} iconOnly intake
        reviewFiles={series.reviewFiles} disabled={saving || disabled} onAssigningChange={setAssigning} onChange={onSaved} onSignedOut={onSignedOut} />
    </div>
    {details?.aniList && <IntakeMatchDialog {...draft} onSaved={onSaved} series={details} match={details.aniList} busy={busy} onSignedOut={onSignedOut}
      onClose={() => { if (!busy) setDetails(null); }} onConfirm={cover => apply(details, cover)} />}
  </>;
}

function IntakeMatchDialog({ series, match, busy, onClose, onConfirm, onSignedOut, onSaved, ...draft }: CoverDraftProps & {
  series: Series; match: IntakeAniListMatch; busy: boolean; onSaved: () => void; onClose: () => void;
  onConfirm: (cover?: CoverChoice) => Promise<void>; onSignedOut: () => void;
}) {
  const [comparing, setComparing] = useState(false);
  const { metadata } = match;

  return <>
    <Modal title={metadata.title} wide onClose={onClose}
      headerClassName="border-b border-line pb-3 sm:pb-4 [&_h2]:wrap-anywhere [&_h2]:text-xl sm:[&_h2]:text-2xl">
      <div className="grid gap-5 sm:grid-cols-[9rem_minmax(0,1fr)] sm:gap-6">
        <aside aria-label="Cover and publication status" className="grid min-w-0 justify-items-start self-start gap-2.5">
          <ProviderCoverPreview src={metadata.providerDetails?.coverUrl ?? undefined}
            largeSrc={metadata.providerDetails?.coverLargeUrl ?? undefined} title={metadata.title}
            className="h-36 max-h-[45dvh] w-24 rounded-lg sm:h-54 sm:w-36 [&_img]:object-top" />
          {metadata.providerUrl && <ActionLink variant="secondary" icon={ExternalLink} href={metadata.providerUrl}
            target="_blank" rel="noreferrer">Open AniList</ActionLink>}
          <MetadataStatus metadata={metadata} />
        </aside>
        <MetadataDescription metadata={metadata} layout="preview" />
      </div>
      <footer className="action-row mt-4 justify-end border-t border-line pt-4">
        {match.revision && series.reviewFiles && <p className="m-0 text-end text-sm text-muted">
          This confirms {series.reviewFiles.length.toLocaleString()} reviewed {series.reviewFiles.length === 1 ? 'file' : 'files'}.
        </p>}
        <Button variant="secondary" disabled={busy} onClick={() => setComparing(true)}>Compare</Button>
        {match.revision && <Button icon={Check} disabled={busy} onClick={() => void onConfirm()}>{busy ? 'Confirming…' : 'Confirm match'}</Button>}
      </footer>
    </Modal>
    {comparing && <AniListComparison {...draft} stage={!!match.revision} onChange={onSaved} rootId={series.rootId} seriesKey={series.key} title={series.title}
      candidate={metadata} onSignedOut={onSignedOut} onClose={() => setComparing(false)} onConfirm={match.revision ? onConfirm : undefined} />}
  </>;
}

export function LinkIntakeMatches({
  series, onSignedOut, onSaved, onFinished, coverDrafts, onCoverDraftChange, busy, disabled, onBusyChange,
}: Omit<Props, 'series'> & {
  series: Series[]; onFinished: () => void; coverDrafts: Record<string, CoverChoice>;
  onCoverDraftChange: (seriesKey: string, choice: CoverChoice | undefined) => void;
  busy: boolean; disabled: boolean; onBusyChange: (busy: boolean) => void;
}) {
  const notify = useToast();
  const matches = series.filter(hasIntakeSuggestion);
  const skipped = series.length - matches.length;

  async function apply() {
    onBusyChange(true);
    const errors: string[] = [];
    const saved: Series[] = [];
    try {
      const token = await getCsrfToken();
      for (const item of matches) {
        try {
          const metadata = await confirmMatch(item, onSignedOut, token, coverDrafts[item.key]);
          if (!metadata) break;
          saved.push({ ...item, title: metadata.title });
          onCoverDraftChange(item.key, undefined);
        } catch (reason) {
          const message = reason instanceof Error ? reason.message : 'Could not confirm match.';
          errors.push(`${item.title} · ${message}`);
        }
      }
      if (saved.length) {
        const skippedMessage = skipped ? ` Skipped ${skipped} without an AniList suggestion.` : '';
        const [first] = saved;
        if (saved.length === 1 && first) {
          notify('success', `Linked ${first.title} to AniList.${skippedMessage}`, linkedSeriesAction(first.rootId, first.key));
        } else {
          notify('success', `${saved.length} series linked to AniList.${skippedMessage}`,
            saved.map(item => linkedSeriesAction(item.rootId, item.key, `Open ${item.title}`)));
        }
        onSaved();
      }
    } catch {
      errors.push('Could not start confirmation. Refresh and try again.');
    } finally {
      const [firstError] = errors;
      if (firstError) notify('error', errors.length === 1 ? firstError : `${errors.length} matches could not be confirmed. ${firstError}`);
      onFinished();
      onBusyChange(false);
    }
  }

  return <Button variant="secondary" icon={Link2} disabled={disabled || !matches.length} aria-busy={busy}
    title={series.length && !matches.length ? 'The selected series have no AniList suggestions' : undefined}
    onClick={() => void apply()}>{busy ? 'Linking…' : 'Link selected to AniList'}</Button>;
}

export type IntakeCoverSource = 'anilist' | 'local';

export function IntakeCoverActions({ series, onSignedOut, onSaved, onCoverDraftChange, active, disabled, onChangeActive }: Omit<Props, 'series'> & {
  series: Series[]; onCoverDraftChange: (seriesKey: string, choice: CoverChoice | undefined) => void;
  active: IntakeCoverSource | null; disabled: boolean; onChangeActive: (source: IntakeCoverSource | null) => void;
}) {
  const notify = useToast();
  const providerCovers = series.flatMap(item => {
    const metadata = item.aniList?.metadata;
    return metadata?.providerId && metadata.providerDetails?.coverUrl
      ? [{ item, choice: { kind: 'anilist', providerId: metadata.providerId } as const }]
      : [];
  });
  const localCovers = series.flatMap(item => item.localCoverCandidateId
    ? [{ item, choice: { kind: 'local', candidateId: item.localCoverCandidateId } as const }]
    : []);

  async function apply(source: IntakeCoverSource) {
    onChangeActive(source);
    const covers = source === 'anilist' ? providerCovers : localCovers;
    let token: string | undefined;
    let applied = 0;
    let saved = 0;
    const errors: string[] = [];
    try {
      for (const { item, choice } of covers) {
        if (!item.hasMetadata || item.aniList?.revision) {
          onCoverDraftChange(item.key, choice);
          applied++;
          continue;
        }
        try {
          token ??= await getCsrfToken();
          const response = await saveSeriesCoverPreference(seriesCoverUrl(item.rootId, item.key), choice, token);
          if (response.status === 401) { onSignedOut(); break; }
          if (!response.ok) {
            const failure = await response.json().catch(() => null) as { message?: string } | null;
            throw new Error(failure?.message ?? 'Could not save the cover.');
          }
          onCoverDraftChange(item.key, undefined);
          applied++;
          saved++;
        } catch (reason) {
          errors.push(`${item.title} · ${reason instanceof Error ? reason.message : 'Could not save the cover.'}`);
        }
      }
      if (saved) onSaved();
      if (applied) {
        const skipped = series.length - covers.length;
        const skippedMessage = skipped ? ` Skipped ${skipped} without that cover source.` : '';
        notify('success', `${source === 'anilist' ? 'AniList' : 'Local'} cover selected for ${applied} series.${skippedMessage}`);
      }
      if (errors[0]) notify('error', errors.length === 1 ? errors[0] : `${errors.length} covers could not be saved. ${errors[0]}`);
    } finally {
      onChangeActive(null);
    }
  }

  return <>
    <Button variant="secondary" icon={ImageIcon} disabled={disabled || !providerCovers.length} aria-busy={active === 'anilist'}
      onClick={() => void apply('anilist')}>{active === 'anilist' ? 'Applying…' : 'Use AniList cover'}</Button>
    <Button variant="secondary" icon={ImageIcon} disabled={disabled || !localCovers.length} aria-busy={active === 'local'}
      title="Use the local thumbnail beside each selected series"
      onClick={() => void apply('local')}>{active === 'local' ? 'Applying…' : 'Use local cover'}</Button>
  </>;
}
