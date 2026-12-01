import { useEffect, useId, useState } from 'react';
import type { FormEvent } from 'react';
import { getCsrfToken } from './api';
import { Button, ModalFooter } from './ui';

export function ChapterCoverage({ url, contentId, volumeHint, chapterHint, onSaved, onSignedOut, published = false }: {
  url: string; contentId: string; volumeHint: string | null; chapterHint: string | null; onSaved: () => void; onSignedOut: () => void;
  published?: boolean;
}) {
  const formId = useId();
  const [start, setStart] = useState<{ volume: string; chapters: string; source?: string } | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      const response = await fetch(url + '?' + new URLSearchParams({ contentId, published: String(published) }), { signal: request.signal });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const chapters = await response.json() as { volume: string | null; chapter: string; source?: string }[];
      if (request.signal.aborted) return;
      const multipleVolumes = new Set(chapters.map(item => item.volume)).size > 1;
      setStart({ volume: multipleVolumes ? '' : chapters.length ? chapters[0]?.volume ?? '' : volumeHint ?? '',
        chapters: chapters.length ? chapters.map(item => multipleVolumes && item.volume ? item.volume + ':' + item.chapter : item.chapter).join(', ')
          : chapterHint ?? '', source: chapters[0]?.source });
    }
    void load().catch(() => { if (!request.signal.aborted) setError('Could not load chapter coverage.'); });
    return () => request.abort();
  }, [url, contentId, volumeHint, chapterHint, onSignedOut, published]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const volume = String(data.get('volume') ?? '').trim();
    const chapters = String(data.get('chapters') ?? '').split(/[,\n]/).map(value => value.trim()).filter(Boolean);
    setBusy(true);
    setError('');
    setSaved(false);
    try {
      const response = await fetch(url + (published ? '?published=true' : ''), { method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() },
        body: JSON.stringify({ contentId, volume, chapters, wholeVolume: volume.length > 0 && chapters.length === 0 }) });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const failure = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(failure?.message ?? 'Could not save chapter coverage.');
      }
      setSaved(true);
      onSaved();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not save chapter coverage.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="grid gap-3">
      {!start && !error && <p role="status">Loading chapter coverage…</p>}
      {start && <form id={formId} onSubmit={save} className="max-w-2xl">
        <label className="grid gap-1">Volume label (optional)<input name="volume" maxLength={13} defaultValue={start.volume} /></label>
        <label className="grid gap-1">Chapters in this file<input name="chapters" maxLength={6000} defaultValue={start.chapters} placeholder="1-12, 5.5" /></label>
        {start.source && <p className="m-0 text-sm text-muted">Detected from {start.source === 'archive' ? 'chapter folders in the archive' : 'the chapter range in the filename'}.</p>}
        <p className="m-0 text-sm text-muted">Enter a volume alone for a whole volume, or list chapters and ranges like 1-12 separated by commas. Clear both fields to restore detected coverage.</p>
        <ModalFooter>
          <Button type="submit" form={formId} disabled={busy}>Save coverage</Button>
        </ModalFooter>
      </form>}
      {saved && <p role="status" className="m-0 text-positive">Chapter coverage saved.</p>}
      {error && <p role="alert" className="m-0 text-danger">{error}</p>}
    </div>
  );
}
