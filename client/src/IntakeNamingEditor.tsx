import { Plus } from 'lucide-react';
import { useEffect, useId, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { getCsrfToken } from './api';
import { ROOTS_URL } from './library';
import { useToast } from './Toast';
import { Button, Modal, ModalFooter } from './ui';

const fields = [
  ['group', 'Release group'], ['title', 'Series title'], ['numbering', 'Volume and chapter'],
  ['volume', 'Volume'], ['chapter', 'Chapter'], ['language', 'Language'], ['edition', 'Edition'],
  ['color', 'Color'], ['censorship', 'Censorship'], ['year', 'Year'], ['original', 'Original filename'],
] as const;
type Settings = { pattern: string; defaultPattern: string; example: string };

export function IntakeNamingEditor({ rootId, title, onSignedOut, onClose, onSaved }: {
  rootId: string; title: string; onSignedOut: () => void; onClose: () => void; onSaved: () => void;
}) {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [pattern, setPattern] = useState('');
  const [preview, setPreview] = useState<{ pattern: string; example?: string } | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const formId = useId();
  const input = useRef<HTMLInputElement>(null);
  const notify = useToast();
  const url = `${ROOTS_URL}/${rootId}/intake-naming`;

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      const response = await fetch(url, { signal: request.signal });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const loaded = await response.json() as Settings;
      if (request.signal.aborted) return;
      setSettings(loaded);
      setPattern(loaded.pattern);
      setPreview({ pattern: loaded.pattern, example: loaded.example });
    }
    void load().catch(() => { if (!request.signal.aborted) setError('Could not load the naming pattern.'); });
    return () => request.abort();
  }, [url, onSignedOut]);

  useEffect(() => {
    if (!settings || preview?.pattern === pattern) return;
    const request = new AbortController();
    const delay = window.setTimeout(async () => {
      try {
        const response = await fetch(`${url}/preview?${new URLSearchParams({ pattern })}`, { signal: request.signal });
        if (response.status === 401) return onSignedOut();
        const example = response.ok ? (await response.json() as { example: string }).example : undefined;
        if (!request.signal.aborted) setPreview({ pattern, example });
      } catch {
        if (!request.signal.aborted) setPreview({ pattern });
      }
    }, 150);
    return () => { window.clearTimeout(delay); request.abort(); };
  }, [onSignedOut, pattern, preview, settings, url]);

  function add(field: string) {
    const start = input.current?.selectionStart ?? pattern.length;
    const end = input.current?.selectionEnd ?? start;
    const token = `{${field}}`;
    const next = pattern.slice(0, start) + token + pattern.slice(end);
    if (next.length > 300) return;
    setPattern(next);
    requestAnimationFrame(() => {
      input.current?.focus();
      input.current?.setSelectionRange(start + token.length, start + token.length);
    });
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (preview?.pattern !== pattern || !preview.example) return;
    setError('');
    setBusy(true);
    try {
      const response = await fetch(url, { method: 'PUT', headers: {
        'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken(),
      }, body: JSON.stringify({ pattern }) });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const details = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(details?.message ?? 'Could not save the naming pattern.');
      }
      notify('success', 'Intake naming pattern saved.');
      onSaved();
      onClose();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Could not save the naming pattern.');
    } finally {
      setBusy(false);
    }
  }

  return <Modal title="Intake file naming" wide onClose={() => { if (!busy) onClose(); }}>
    <p className="mb-3 text-sm text-muted wrap-anywhere">{title}</p>
    {error && <p role="alert" className="text-danger">{error}</p>}
    {!settings && !error && <p role="status">Loading naming pattern…</p>}
    {settings && <form id={formId} onSubmit={save}>
      <label className="grid gap-1">Filename pattern
        <input ref={input} value={pattern} maxLength={300} disabled={busy} onChange={event => setPattern(event.target.value)} />
        <span className="text-sm text-muted">Add a field at the cursor. The transfer keeps the original file extension.</span>
      </label>
      <div className="flex flex-wrap gap-2" aria-label="Filename fields" role="group">
        {fields.map(([field, label]) => <Button key={field} icon={Plus} disabled={busy} size="compact" variant="secondary"
          onClick={() => add(field)}>{label}</Button>)}
      </div>
      <div className="grid gap-1 rounded-lg border border-line bg-inset p-3" aria-live="polite">
        <span className="text-sm font-semibold">Example destination</span>
        {preview?.pattern !== pattern ? <span className="text-sm text-muted">Updating preview…</span> :
          preview.example ? <code className="wrap-anywhere">{preview.example}</code> :
            <span className="text-sm text-danger">Include a series title or original filename and use available fields.</span>}
        <span className="text-sm text-muted">Missing fields are skipped. Keeping both copies adds a numbered variant suffix.</span>
      </div>
      <ModalFooter>
        <Button variant="ghost" disabled={busy} onClick={() => setPattern(settings.defaultPattern)}>Restore default</Button>
        <Button variant="secondary" disabled={busy} onClick={onClose}>Cancel</Button>
        <Button type="submit" form={formId} disabled={busy || preview?.pattern !== pattern || !preview.example}>{busy ? 'Saving…' : 'Save pattern'}</Button>
      </ModalFooter>
    </form>}
  </Modal>;
}
