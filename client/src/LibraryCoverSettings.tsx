import { Check, Eye } from 'lucide-react';
import { useEffect, useEffectEvent, useId, useRef, useState } from 'react';
import { getCsrfToken } from './api';
import { useToast } from './Toast';

export const defaultCoverColumns = 10;
const preferencesUrl = '/api/library/preferences';

export function CoverDensity({ columns, onChange, onSignedOut }: {
  columns: number; onChange: (columns: number) => void; onSignedOut: () => void;
}) {
  const id = useId();
  const notify = useToast();
  const [ready, setReady] = useState(false);
  const requested = useRef<number | null>(null);
  const saving = useRef(false);
  const savedValue = useRef(columns);
  const loadResult = useEffectEvent((response: Response, preferences?: { coverColumns: number }) => {
    if (response.status === 401) return onSignedOut();
    if (!preferences) return notify('error', 'Could not load the covers-per-row setting.');
    savedValue.current = preferences.coverColumns;
    onChange(preferences.coverColumns);
    setReady(true);
  });
  const loadError = useEffectEvent(() => notify('error', 'Could not load the covers-per-row setting.'));

  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch(preferencesUrl, { signal: controller.signal });
        const preferences = response.ok ? await response.json() as { coverColumns: number } : undefined;
        if (!controller.signal.aborted) loadResult(response, preferences);
      } catch {
        if (!controller.signal.aborted) loadError();
      }
    })();
    return () => controller.abort();
  }, []);

  async function save(value: number) {
    onChange(value);
    requested.current = value;
    if (saving.current) return;
    saving.current = true;
    try {
      const token = await getCsrfToken();
      while (requested.current !== null) {
        const coverColumns = requested.current;
        requested.current = null;
        const response = await fetch(preferencesUrl, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': token },
          body: JSON.stringify({ coverColumns }),
          keepalive: true,
        });
        if (response.status === 401) return onSignedOut();
        if (!response.ok) throw new Error('Could not save the covers-per-row setting.');
        savedValue.current = coverColumns;
      }
    } catch {
      onChange(savedValue.current);
      notify('error', 'Could not save the covers-per-row setting.');
    } finally {
      requested.current = null;
      saving.current = false;
    }
  }

  return <div className="flex w-full max-w-64 flex-wrap items-center gap-x-3 gap-y-1">
    <label htmlFor={id} className="text-sm font-medium">Covers per row</label>
    <input id={id} type="range" min={2} max={14} value={columns} disabled={!ready}
      className="w-22 grow cursor-pointer accent-accent disabled:cursor-default"
      onChange={event => void save(Number(event.currentTarget.value))} />
    <output htmlFor={id} className="w-5 text-end text-sm tabular-nums text-muted">{columns}</output>
  </div>;
}

export type CoverReading = { status: 'unstarted' | 'reading' | 'completed'; unit: 'volumes' | 'chapters' | null; read: number; total: number };

export function CoverReadingOverlay({ reading }: { reading: CoverReading }) {
  const [hoverX, setHoverX] = useState<number | null>(null);
  const completed = reading.status === 'completed';
  const Icon = completed ? Check : Eye;
  const label = completed ? 'Completed' : 'Reading';
  const unit = reading.total === 1 ? reading.unit?.slice(0, -1) : reading.unit;
  const count = `${reading.read}/${reading.total} ${unit}`;
  return <>
    {reading.status !== 'unstarted' && <span role="img" aria-label={label}
      className="pointer-events-none absolute inset-e-0 top-0 size-10 rounded-tr-lg bg-accent text-accent-ink
        [clip-path:polygon(0_0,100%_0,100%_100%)]">
      <Icon aria-hidden="true" className="absolute inset-e-0.5 top-0.5 size-4" />
    </span>}
    {!!reading.unit && reading.total > 0 && <div role="progressbar" aria-label="Reading progress"
      aria-valuemin={0} aria-valuemax={reading.total} aria-valuenow={reading.read} aria-valuetext={count}
      className="absolute inset-x-0 bottom-0 h-[5px] rounded-b-lg bg-black/65"
      onPointerMove={event => {
        if (event.pointerType !== 'touch') setHoverX(event.clientX - event.currentTarget.getBoundingClientRect().left);
      }}
      onPointerLeave={() => setHoverX(null)}>
      <span className="block h-full max-w-full rounded-b-lg bg-accent" style={{ width: `${reading.read / reading.total * 100}%` }} />
      {hoverX !== null && <span role="tooltip" className="pointer-events-none absolute bottom-full z-10 mb-1 -translate-x-1/2
        whitespace-nowrap rounded-md border border-line bg-panel px-2 py-1 text-xs tabular-nums text-ink shadow-md" style={{ left: hoverX }}>
        {count}
      </span>}
    </div>}
  </>;
}
