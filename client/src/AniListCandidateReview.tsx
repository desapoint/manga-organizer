import { Bookmark, Check, ExternalLink } from 'lucide-react';
import { useState } from 'react';
import { AniListCandidatePager, AniListComparison } from './AniListComparison';
import type { ComponentProps } from 'react';
import { ProviderCoverPreview } from './SeriesCover';
import type { CoverChoice } from './SeriesCoverPicker';
import { MetadataDescription, MetadataStatus } from './SeriesInfo';
import type { Metadata } from './SeriesInfo';
import { ActionLink, Button, Modal, ModalFooter } from './ui';

export type CandidateReview = { index: number; view: 'details' | 'compare' };

export function AniListCandidateReview({ matches, review, onClose, onConfirm, onSelectForLater, confirmLabel = 'Confirm match',
  reviewedFileCount, ...comparison }: Omit<ComponentProps<typeof AniListComparison>, 'candidate' | 'navigation' | 'onConfirm' | 'onSelectForLater'> & {
  matches: Metadata[]; review: CandidateReview; reviewedFileCount?: number;
  onConfirm?: (candidate: Metadata, cover?: CoverChoice) => void | Promise<void>;
  onSelectForLater?: (candidate: Metadata, cover?: CoverChoice) => void;
}) {
  const [index, setIndex] = useState(review.index);
  const [comparing, setComparing] = useState(review.view === 'compare');
  const [confirming, setConfirming] = useState(false);
  const candidate = matches[index];
  if (!candidate) return null;
  const navigation = { index, count: matches.length, onNavigate: setIndex };
  const deferMatch = onSelectForLater ? (cover?: CoverChoice) => {
    onSelectForLater(candidate, cover);
    onClose();
  } : undefined;

  const confirmDetails = async () => {
    if (!onConfirm || confirming) return;
    setConfirming(true);
    try {
      await onConfirm(candidate);
    } finally {
      setConfirming(false);
    }
  };

  return <>
    {review.view === 'details' && <Modal title={candidate.title} wide onClose={() => { if (!confirming) onClose(); }}
      headerClassName="border-b border-line pb-3 sm:pb-4 [&_h2]:wrap-anywhere [&_h2]:text-xl sm:[&_h2]:text-2xl">
      <div className="grid gap-5 sm:grid-cols-[9rem_minmax(0,1fr)] sm:gap-6">
        <aside aria-label="Cover and publication status" className="grid min-w-0 justify-items-start self-start gap-2.5">
          <ProviderCoverPreview src={candidate.providerDetails?.coverUrl ?? undefined}
            largeSrc={candidate.providerDetails?.coverLargeUrl ?? undefined} title={candidate.title}
            className="h-36 max-h-[45dvh] w-24 rounded-lg sm:h-54 sm:w-36 [&_img]:object-top" />
          {candidate.providerUrl && <ActionLink variant="secondary" icon={ExternalLink} href={candidate.providerUrl}
            target="_blank" rel="noreferrer">Open AniList</ActionLink>}
          <MetadataStatus metadata={candidate} />
        </aside>
        <MetadataDescription key={candidate.providerId} metadata={candidate} layout="preview" />
      </div>
      <ModalFooter>
        <AniListCandidatePager {...navigation} disabled={confirming} />
        {reviewedFileCount !== undefined && <p className="m-0 text-end text-sm text-muted">
          Confirmation applies to {reviewedFileCount.toLocaleString()} reviewed {reviewedFileCount === 1 ? 'file' : 'files'}.
        </p>}
        <Button variant="secondary" disabled={confirming} onClick={() => setComparing(true)}>Compare</Button>
        {deferMatch && <Button variant="secondary" icon={Bookmark} disabled={confirming}
          onClick={() => deferMatch()}>Select for later</Button>}
        {onConfirm && <Button icon={Check} disabled={confirming} aria-busy={confirming} onClick={() => void confirmDetails()}>
          {confirming ? 'Confirming…' : confirmLabel}
        </Button>}
      </ModalFooter>
    </Modal>}
    {comparing && <AniListComparison {...comparison} candidate={candidate} navigation={navigation} confirmLabel={confirmLabel}
      onClose={review.view === 'details' ? () => setComparing(false) : onClose}
      onSelectForLater={deferMatch}
      onConfirm={onConfirm ? cover => onConfirm(candidate, cover) : undefined} />}
  </>;
}
