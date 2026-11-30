import { ChevronDown, ChevronUp, Plus, X } from 'lucide-react';
import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { getCsrfToken } from './api';
import { intakeTargetFor, ROOTS_URL } from './library';
import type { LibraryRoot } from './library';
import { Select } from './Select';
import { useToast } from './Toast';
import { Button, Modal } from './ui';

const matchFields = [
  { value: 'language', label: 'Release language' }, { value: 'edition', label: 'Release edition' },
  { value: 'series', label: 'Series title' }, { value: 'tag', label: 'Series tag' },
] as const;
type Rule = { field: typeof matchFields[number]['value']; value: string; destination: string };
type Draft = Rule & { key: number };

export function IntakeRoutingEditor({ source, folders, onSignedOut, onClose, onSaved }: {
  source: LibraryRoot; folders: LibraryRoot[]; onSignedOut: () => void; onClose: () => void; onSaved: () => void;
}) {
  const [rules, setRules] = useState<Draft[] | null>(null);
  const [nextKey, setNextKey] = useState(0);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const notify = useToast();
  const fallback = intakeTargetFor(source, folders);
  const targets = folders.filter(folder => folder.kind !== 'import');
  const url = `${ROOTS_URL}/${source.id}/intake-rules`;

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      const response = await fetch(url, { signal: request.signal });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const saved = await response.json() as Rule[];
      if (request.signal.aborted) return;
      setRules(saved.map((rule, key) => ({ ...rule, key })));
      setNextKey(saved.length);
    }
    void load().catch(() => { if (!request.signal.aborted) setError('Could not load the routing rules.'); });
    return () => request.abort();
  }, [onSignedOut, url]);

  function update(key: number, values: Partial<Rule>) {
    setRules(previous => previous?.map(rule => rule.key === key ? { ...rule, ...values } : rule) ?? null);
  }

  function move(index: number, direction: number) {
    if (!rules) return;
    const reordered = [...rules];
    const [rule] = reordered.splice(index, 1);
    if (!rule) return;
    reordered.splice(index + direction, 0, rule);
    setRules(reordered);
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!rules) return;
    setBusy(true);
    setError('');
    try {
      const response = await fetch(url, { method: 'PUT', headers: {
        'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken(),
      }, body: JSON.stringify({ rules: rules.map(({ field, value, destination }) => ({ field, value, destination })) }) });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const detail = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(detail?.message ?? 'Could not save the routing rules.');
      }
      notify('success', 'Intake routing rules saved.');
      onSaved();
      onClose();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Could not save the routing rules.');
    } finally {
      setBusy(false);
    }
  }

  return <Modal title="Intake routing rules" wide onClose={() => { if (!busy) onClose(); }}>
    <p className="mb-3 text-sm text-muted">{source.name || source.path}</p>
    {error && <p role="alert" className="text-danger">{error}</p>}
    {!rules && !error && <p role="status">Loading routing rules…</p>}
    {rules && <form onSubmit={save}>
      <p className="m-0 text-sm text-muted">The first matching rule sets the destination.
        {' '}{fallback ? `Other files go to ${fallback.name || fallback.path}.` : 'Other files remain in Import.'}</p>
      {rules.map((rule, index) => <fieldset key={rule.key} className="grid min-w-0 gap-2 rounded-lg border border-line p-3">
        <legend className="px-1 text-sm">Rule {index + 1}</legend>
        <div className="grid min-w-0 items-end gap-2 sm:grid-cols-3">
          <Select label="Match field" options={matchFields} value={rule.field} disabled={busy}
            onChange={field => update(rule.key, { field, value: '' })} />
          <label className="grid min-w-0 gap-1">Match value
            <input aria-label={`Match value for rule ${index + 1}`} value={rule.value} required maxLength={300}
              placeholder={rule.field === 'language' ? 'en, fr, ja' : undefined} disabled={busy}
              onChange={event => update(rule.key, { value: event.target.value })} />
          </label>
          <Select label="Send to Library" value={rule.destination} disabled={busy}
            options={[{ value: '', label: 'Select a library' }, ...targets.map(folder => ({ value: folder.id, label: folder.name || folder.path }))]}
            onChange={destination => update(rule.key, { destination })} />
        </div>
        <div className="action-row justify-end">
          <Button variant="ghost" icon={ChevronUp} disabled={busy || index === 0} aria-label={`Move rule ${index + 1} up`}
            onClick={() => move(index, -1)} />
          <Button variant="ghost" icon={ChevronDown} disabled={busy || index === rules.length - 1} aria-label={`Move rule ${index + 1} down`}
            onClick={() => move(index, 1)} />
          <Button variant="ghost" icon={X} disabled={busy} aria-label={`Remove rule ${index + 1}`}
            onClick={() => setRules(rules.filter(candidate => candidate.key !== rule.key))} />
        </div>
      </fieldset>)}
      <div className="action-row justify-between">
        <Button variant="secondary" icon={Plus} disabled={busy || !targets.length || rules.length >= 20} onClick={() => {
          setRules([...rules, { key: nextKey, field: 'language', value: '', destination: '' }]);
          setNextKey(nextKey + 1);
        }}>Add rule</Button>
        <Button type="submit" disabled={busy || rules.some(rule => !rule.value.trim() || !rule.destination)}>
          {busy ? 'Saving…' : 'Save rules'}
        </Button>
      </div>
    </form>}
  </Modal>;
}
