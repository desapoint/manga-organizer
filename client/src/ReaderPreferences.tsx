import { ZoomIn, ZoomOut } from 'lucide-react';
import { useEffect, useId, useState } from 'react';
import { getCsrfToken } from './api';
import { Select } from './Select';
import { Button, RangeSlider, SectionHeader, SegmentedControl } from './ui';

const fitOptions = [{ value: 'page', label: 'Fit page' }, { value: 'width', label: 'Fit width' },
  { value: 'height', label: 'Fit height' }, { value: 'original', label: 'Original size' }] as const;
const directions = [{ value: 'rtl', label: 'Right to left' }, { value: 'ltr', label: 'Left to right' }] as const;
const layouts = [{ value: 'single', label: 'Single page' }, { value: 'spread', label: 'Two pages' }] as const;
const modes = [{ value: 'paged', label: 'Paged' }, { value: 'vertical', label: 'Vertical scroll' },
  { value: 'horizontal', label: 'Horizontal scroll' }] as const;

export type ReaderSettings = {
  direction: typeof directions[number]['value'];
  layout: typeof layouts[number]['value'];
  fit: typeof fitOptions[number]['value'];
  zoom: number;
  zoneWidth: number;
  mode: typeof modes[number]['value'];
  readingWidth: number;
};

export type ReaderPreferences = { defaults: ReaderSettings | null; series: ReaderSettings | null };

export const readerDefaultsUrl = '/api/reader/preferences';

function readOption<T extends string>(key: string, options: readonly { value: T }[], fallback: T): T {
  const saved = localStorage.getItem(key);
  return options.find(option => option.value === saved)?.value ?? fallback;
}

export function readBrowserReaderSettings(): ReaderSettings {
  const builtIn: ReaderSettings = { direction: 'rtl', layout: 'single', fit: 'page', zoom: 100, zoneWidth: 25,
    mode: 'paged', readingWidth: 800 };
  try {
    const savedZone = localStorage.getItem('manga-organizer-reader-zone-width');
    const zoneWidth = Number(savedZone);
    return {
      ...builtIn,
      direction: readOption('manga-organizer-reader-direction', directions, builtIn.direction),
      layout: readOption('manga-organizer-reader-layout', layouts, builtIn.layout),
      fit: readOption('manga-organizer-reader-fit', fitOptions, builtIn.fit),
      zoneWidth: savedZone !== null && Number.isInteger(zoneWidth) && zoneWidth >= 0 && zoneWidth <= 50 ? zoneWidth : builtIn.zoneWidth,
    };
  } catch {
    return builtIn;
  }
}

export function putReaderPreferences(url: string, body: ReaderSettings | { settings: ReaderSettings | null }) {
  return getCsrfToken().then(token => fetch(url, {
    method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': token }, body: JSON.stringify(body),
  }));
}

export function ReaderPreferenceFields({ settings, onChange, disabled, inReader = false }: {
  settings: ReaderSettings; onChange: (settings: ReaderSettings) => void; disabled: boolean; inReader?: boolean;
}) {
  const { direction, layout, fit, zoom, zoneWidth, mode, readingWidth } = settings;
  const adjustZoom = (value: number) => onChange({ ...settings, zoom: Math.max(50, Math.min(300, value)) });
  return <fieldset disabled={disabled} className="m-0 grid min-w-0 gap-4 border-0 p-0">
    <legend className="sr-only">Reader behavior</legend>
    <Select label="Viewer mode" options={modes} value={mode} disabled={disabled} className="max-w-64"
      onChange={mode => onChange({ ...settings, mode })} />
    {mode !== 'vertical' && <SegmentedControl label="Reading direction" options={directions} value={direction} onChange={direction => onChange({ ...settings, direction })} />}
    {mode === 'paged' && <>
      <SegmentedControl label="Page layout" options={layouts} value={layout} onChange={layout => onChange({ ...settings, layout })} />
      <SegmentedControl label="Image fitting" options={fitOptions} value={fit} onChange={fit => onChange({ ...settings, fit })} compactOnNarrowScreens />
    </>}
    {mode === 'vertical' && <label className="grid gap-1">
      <span className="flex justify-between gap-2">Maximum reading width <span aria-hidden="true">{readingWidth} px</span></span>
      <RangeSlider min={320} max={1600} step={20} value={readingWidth} aria-valuetext={`${readingWidth} pixels`}
        onChange={event => onChange({ ...settings, readingWidth: event.currentTarget.valueAsNumber })} />
    </label>}
    <div className="action-row" role="group" aria-label={inReader ? 'Page zoom' : 'Starting zoom'}>
      {!inReader && <span className="text-sm">Starting zoom</span>}
      <Button variant="secondary" icon={ZoomOut} aria-label="Zoom out" disabled={zoom <= 50} onClick={() => adjustZoom(zoom - 25)} />
      <output className="min-w-14 text-center tabular-nums" aria-live="polite">{Math.round(zoom)}%</output>
      <Button variant="secondary" icon={ZoomIn} aria-label="Zoom in" disabled={zoom >= 300} onClick={() => adjustZoom(zoom + 25)} />
      <Button variant="ghost" onClick={() => adjustZoom(100)} disabled={zoom === 100}>Reset zoom</Button>
    </div>
    {mode === 'paged' && <label className="grid gap-1">
      <span className="flex justify-between gap-2">Page turn zone width <span aria-hidden="true">{zoneWidth}%</span></span>
      <RangeSlider min={0} max={50} value={zoneWidth} aria-valuetext={`${zoneWidth}% on each side`}
        onChange={event => onChange({ ...settings, zoneWidth: event.currentTarget.valueAsNumber })} />
      {inReader && <span aria-hidden="true" className="relative block h-4 overflow-hidden rounded border border-control bg-reader-canvas sm:hidden">
        {zoneWidth > 0 && <>
          <span className="reader-page-turn-preview absolute inset-y-0 left-0" style={{ width: `${zoneWidth}%` }} />
          <span className="reader-page-turn-preview absolute inset-y-0 right-0" style={{ width: `${zoneWidth}%` }} />
        </>}
      </span>}
      <span className="text-sm text-muted">Each edge uses this width. Set to 0% to turn off.</span>
    </label>}
  </fieldset>;
}

export function ReaderDefaultsSetting({ onSignedOut }: { onSignedOut: () => void }) {
  const heading = useId();
  const [settings, setSettings] = useState<ReaderSettings>();
  const [saving, setSaving] = useState(false);
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      try {
        const response = await fetch(readerDefaultsUrl, { signal: request.signal });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error();
        const { defaults } = await response.json() as Pick<ReaderPreferences, 'defaults'>;
        if (!request.signal.aborted) setSettings(defaults ?? readBrowserReaderSettings());
      } catch {
        if (!request.signal.aborted) setError('Could not load reader defaults.');
      }
    }
    void load();
    return () => request.abort();
  }, [attempt, onSignedOut]);

  async function save() {
    if (!settings || saving) return;
    setSaving(true);
    setStatus('');
    setError('');
    try {
      const response = await putReaderPreferences(readerDefaultsUrl, settings);
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      setStatus('Reader defaults saved.');
    } catch {
      setError('Could not save reader defaults.');
    } finally {
      setSaving(false);
    }
  }

  return <section className="surface grid gap-4 p-4 sm:p-5" aria-labelledby={heading}>
    <SectionHeader id={heading} title="Reader defaults" />
    {settings ? <form className="max-w-xl" onSubmit={event => { event.preventDefault(); void save(); }}>
      <ReaderPreferenceFields settings={settings} disabled={saving} onChange={next => { setStatus(''); setSettings(next); }} />
      <div className="action-row">
        <Button type="submit" disabled={saving}>{saving ? 'Saving…' : 'Save reader defaults'}</Button>
        {status && <span role="status" className="text-sm text-muted">{status}</span>}
      </div>
    </form> : error ? <Button variant="secondary" className="justify-self-start" onClick={() => { setError(''); setAttempt(value => value + 1); }}>Retry</Button>
      : <p role="status" className="m-0">Loading reader defaults…</p>}
    {error && <p role="alert" className="m-0 text-danger">{error}</p>}
  </section>;
}
