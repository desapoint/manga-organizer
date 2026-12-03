import { ChevronLeft, ChevronRight, ZoomIn, ZoomOut } from 'lucide-react';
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
  zoneWidth: number;
  mode: typeof modes[number]['value'];
  readingWidth: number;
  readingWidthPercent?: number;
};

export type ReaderPreferences = { defaults: ReaderSettings | null; series: ReaderSettings | null };

export const readerDefaultsUrl = '/api/reader/preferences';
const initialWidth = 60;

export function initialReadingWidth(settings: ReaderSettings) {
  return settings.readingWidthPercent ?? (settings.readingWidth === 800 ? initialWidth
    : Math.max(25, Math.min(100, Math.round(settings.readingWidth * 100 / 1280))));
}

function readOption<T extends string>(key: string, options: readonly { value: T }[], fallback: T): T {
  const saved = localStorage.getItem(key);
  return options.find(option => option.value === saved)?.value ?? fallback;
}

export function readBrowserReaderSettings(): ReaderSettings {
  const builtIn: ReaderSettings = { direction: 'rtl', layout: 'single', fit: 'page', zoneWidth: 25,
    mode: 'paged', readingWidth: 800, readingWidthPercent: initialWidth };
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

function withoutZoom({ zoom: _legacyZoom, ...settings }: ReaderSettings & { zoom?: number }) {
  return settings;
}

export function putReaderPreferences(url: string, body: ReaderSettings | { settings: ReaderSettings | null }) {
  const preferences = 'settings' in body ? { settings: body.settings && withoutZoom(body.settings) } : withoutZoom(body);
  return getCsrfToken().then(token => fetch(url, {
    method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': token }, body: JSON.stringify(preferences),
  }));
}

export function ReaderPreferenceFields({ settings, onChange, disabled, zoomControls }: {
  settings: ReaderSettings; onChange: (settings: ReaderSettings) => void; disabled: boolean;
  zoomControls?: { value: number; onChange: (value: number) => void };
}) {
  const { direction, layout, fit, zoneWidth, mode } = settings;
  const inReader = zoomControls !== undefined;
  const zoom = zoomControls?.value ?? 100;
  const width = initialReadingWidth(settings);
  const widthId = useId();
  const zoneId = useId();
  const labelClass = 'text-sm font-medium';
  return <fieldset disabled={disabled} className={`m-0 grid min-w-0 border-0 p-0 ${inReader ? 'gap-4' :
    mode === 'horizontal' ? '' : 'gap-6 @3xl:grid-cols-2 @3xl:gap-8'}`}>
    <legend className="sr-only">Reader behavior</legend>
    <div className="grid min-w-0 content-start gap-4">
      <Select label="Viewer mode" options={modes} value={mode} disabled={disabled} className="max-w-64"
        onChange={mode => onChange({ ...settings, mode })} />
      {mode !== 'vertical' && <div className="grid justify-items-start gap-1.5">
        {!inReader && <span className={labelClass} aria-hidden="true">Reading direction</span>}
        <SegmentedControl label="Reading direction" options={directions} value={direction} onChange={direction => onChange({ ...settings, direction })} />
      </div>}
      {mode === 'paged' && <div className="grid justify-items-start gap-1.5">
        {!inReader && <span className={labelClass} aria-hidden="true">Page layout</span>}
        <SegmentedControl label="Page layout" options={layouts} value={layout} onChange={layout => onChange({ ...settings, layout })} />
      </div>}
    </div>
    {(mode !== 'horizontal' || inReader) && <div className={`grid min-w-0 content-start gap-4 ${inReader ? '' : '@3xl:border-s @3xl:border-line @3xl:ps-8'}`}>
      {mode === 'paged' && <div className="grid justify-items-start gap-1.5">
        {!inReader && <span className={labelClass} aria-hidden="true">Image fitting</span>}
        <SegmentedControl label="Image fitting" options={fitOptions} value={fit} onChange={fit => onChange({ ...settings, fit })} compactOnNarrowScreens />
      </div>}
      {mode === 'vertical' && <div className="grid gap-1">
        <label htmlFor={widthId} className="flex justify-between gap-2 font-medium">Initial reading width <span aria-hidden="true" className="tabular-nums">{width}%</span></label>
        <RangeSlider id={widthId} min={25} max={100} value={width} aria-valuetext={`${width}% of reader width`} aria-describedby={`${widthId}-hint`}
          onChange={event => onChange({ ...settings, readingWidthPercent: event.currentTarget.valueAsNumber })} />
        <span id={`${widthId}-hint`} className="text-sm text-muted">Share of the available reader width at 100% zoom.</span>
      </div>}
      {zoomControls && <div className="grid gap-1.5" role="group" aria-label="Current zoom">
        <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
          <span className={labelClass} aria-hidden="true">Current zoom</span>
          <output className="text-sm font-semibold tabular-nums" aria-live="polite">{Math.round(zoom)}%</output>
        </div>
        <div className="action-row">
          <Button variant="secondary" icon={ZoomOut} aria-label="Zoom out" disabled={zoom <= 50} onClick={() => zoomControls.onChange(zoom - 25)} />
          <Button variant="secondary" icon={ZoomIn} aria-label="Zoom in" disabled={zoom >= 300} onClick={() => zoomControls.onChange(zoom + 25)} />
          <Button variant="ghost" onClick={() => zoomControls.onChange(100)} disabled={zoom === 100}>Reset zoom</Button>
        </div>
      </div>}
      {mode === 'paged' && <div className="grid gap-1">
        <label htmlFor={zoneId} className="flex justify-between gap-2 font-medium">Page turn zone width <span aria-hidden="true" className="tabular-nums">{zoneWidth}%</span></label>
        <RangeSlider id={zoneId} min={0} max={50} value={zoneWidth} aria-valuetext={`${zoneWidth}% on each side`} aria-describedby={`${zoneId}-hint`}
          onChange={event => onChange({ ...settings, zoneWidth: event.currentTarget.valueAsNumber })} />
        <span aria-hidden="true" className={inReader ? 'sm:hidden' : ''}>
          <span className={`relative block overflow-hidden rounded-lg border border-control bg-inset ${inReader ? 'h-4' : 'h-12'}`}>
            {zoneWidth > 0 && <>
              <span className="reader-page-turn-preview absolute inset-y-0 left-0" style={{ width: `${zoneWidth}%` }} />
              <span className="reader-page-turn-preview absolute inset-y-0 right-0" style={{ width: `${zoneWidth}%` }} />
            </>}
          </span>
          {!inReader && <span className="mt-1.5 flex justify-between gap-2 text-xs text-muted">
            <span className="flex items-center gap-1"><ChevronLeft className="size-4" />{direction === 'rtl' ? 'Next page' : 'Previous page'}</span>
            <span className="flex items-center gap-1">{direction === 'rtl' ? 'Previous page' : 'Next page'}<ChevronRight className="size-4" /></span>
          </span>}
        </span>
        <span id={`${zoneId}-hint`} className="text-sm text-muted">Each edge uses this width. Set to 0% to turn off.</span>
      </div>}
    </div>}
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

  return <section className="surface @container grid gap-5 p-4 sm:p-5" aria-labelledby={heading}>
    <div className="grid gap-1">
      <SectionHeader id={heading} title="Reader defaults" />
      <p className="m-0 text-sm text-muted">Used for series that follow your reader defaults.</p>
    </div>
    {settings ? <form className="grid gap-5" onSubmit={event => { event.preventDefault(); void save(); }}>
      <ReaderPreferenceFields settings={settings} disabled={saving} onChange={next => { setStatus(''); setSettings(next); }} />
      <div className="action-row border-t border-line pt-4 @3xl:justify-end">
        <Button type="submit" disabled={saving}>{saving ? 'Saving…' : 'Save reader defaults'}</Button>
        {status && <span role="status" className="text-sm text-muted">{status}</span>}
      </div>
    </form> : error ? <Button variant="secondary" className="justify-self-start" onClick={() => { setError(''); setAttempt(value => value + 1); }}>Retry</Button>
      : <p role="status" className="m-0">Loading reader defaults…</p>}
    {error && <p role="alert" className="m-0 text-danger">{error}</p>}
  </section>;
}
