import { useEffect, useState } from 'react';
import { putReaderPreferences, readerProfileChoices, readerProfileLabel } from './ReaderPreferences';
import type { ReaderProfile, ReaderProfileChoice } from './ReaderPreferences';
import { Select } from './Select';
import { useToast } from './Toast';
import { Modal } from './ui';

export function SeriesReaderProfile({ seriesUrl, onClose, onSignedOut }: {
  seriesUrl: string; onClose: () => void; onSignedOut: () => void;
}) {
  const url = `${seriesUrl}/reader-profile`;
  const notify = useToast();
  const [profile, setProfile] = useState<ReaderProfileChoice>();
  const [detected, setDetected] = useState<ReaderProfile | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      try {
        const response = await fetch(url, { signal: request.signal });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        const saved = await response.json() as { profile: ReaderProfileChoice; detectedProfile: ReaderProfile | null };
        if (!request.signal.aborted) {
          setProfile(saved.profile);
          setDetected(saved.detectedProfile);
        }
      } catch {
        if (!request.signal.aborted) setError('Could not load the series profile.');
      }
    }
    void load();
    return () => request.abort();
  }, [onSignedOut, url]);

  async function save(choice: ReaderProfileChoice) {
    if (choice === 'custom' || saving) return;
    setSaving(true);
    setError('');
    try {
      const response = await putReaderPreferences(url, { profile: choice, settings: null });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      setProfile(choice);
      notify('success', 'Series reader profile saved.');
    } catch {
      notify('error', 'Could not save the series profile.');
    } finally {
      setSaving(false);
    }
  }

  return <Modal title="Reader profile" onClose={() => { if (!saving) onClose(); }}>
    <div className="grid gap-3">
      {profile ? <>
        <Select label="Reader profile" value={profile} options={readerProfileChoices.filter(option => option.value !== 'custom' || profile === 'custom')}
          onChange={choice => void save(choice)} disabled={saving} hideLabel />
        <p className="m-0 text-sm text-muted">Automatic uses the {readerProfileLabel(detected ?? 'default')} profile.</p>
      </> : !error && <p role="status" className="m-0 text-sm text-muted">Loading reader profile…</p>}
      {error && <p role="alert" className="m-0 text-sm text-danger">{error}</p>}
    </div>
  </Modal>;
}
