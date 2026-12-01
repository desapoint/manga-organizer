import { Search } from 'lucide-react';
import { useEffect, useId, useRef, useState } from 'react';
import type { KeyboardEvent } from 'react';

export function TagPicker({ label, tags, disabled, onSelect }: {
  label: string; tags: string[]; disabled?: boolean; onSelect: (tag: string) => void;
}) {
  const id = useId();
  const listId = id + '-tags';
  const list = useRef<HTMLUListElement>(null);
  const [query, setQuery] = useState('');
  const [open, setOpen] = useState(false);
  const [highlight, setHighlight] = useState(0);
  const search = query.trim().toLocaleLowerCase();
  const matches = search ? tags.filter(tag => tag.toLocaleLowerCase().includes(search)) : tags;
  const expanded = open && !disabled;
  const current = Math.min(highlight, matches.length - 1);
  const activeTag = matches[current];

  useEffect(() => {
    if (expanded) list.current?.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: 'nearest' });
  }, [expanded, activeTag, query]);

  function close() {
    setOpen(false);
    setQuery('');
    setHighlight(0);
  }

  function select(tag: string) {
    close();
    onSelect(tag);
  }

  function handleKey(event: KeyboardEvent<HTMLInputElement>) {
    if (event.nativeEvent.isComposing) return;
    switch (event.key) {
      case 'ArrowDown':
      case 'ArrowUp': {
        event.preventDefault();
        const step = event.key === 'ArrowDown' ? 1 : -1;
        if (matches.length > 0) {
          const from = expanded ? current : step === 1 ? -1 : 0;
          setHighlight((from + step + matches.length) % matches.length);
        }
        setOpen(true);
        break;
      }
      case 'Enter':
        event.preventDefault();
        if (expanded && activeTag !== undefined) select(activeTag);
        else setOpen(true);
        break;
      case 'Escape':
        if (expanded) {
          event.preventDefault();
          event.stopPropagation();
          close();
        }
        break;
    }
  }

  return <div className="grid min-w-0 gap-1.5">
    <label htmlFor={id}>{label}</label>
    <div className="relative min-w-0">
      <Search aria-hidden="true" className="pointer-events-none absolute start-3 top-1/2 size-4 -translate-y-1/2 text-muted" />
      <input id={id} type="text" role="combobox" autoComplete="off" aria-autocomplete="list" aria-expanded={expanded}
        aria-controls={expanded ? listId : undefined}
        aria-activedescendant={expanded && activeTag !== undefined ? `${listId}-${current}` : undefined}
        className="w-full ps-9 disabled:opacity-65" placeholder="Search tags" disabled={disabled} value={query}
        onFocus={() => setOpen(true)} onClick={() => setOpen(true)} onBlur={close} onKeyDown={handleKey}
        onChange={event => { setQuery(event.target.value); setHighlight(0); setOpen(true); }} />
      {expanded && <div className="absolute inset-x-0 top-full z-20 mt-1.5 overflow-hidden rounded-xl border border-control bg-elevated shadow-lg">
        <ul ref={list} id={listId} role="listbox" aria-label={label} className="m-0 max-h-52 list-none overflow-y-auto p-1.5 select-none empty:p-0">
          {matches.map((tag, index) => <li key={tag} id={`${listId}-${index}`} role="option" aria-selected={index === current}
            className="flex min-h-9 cursor-pointer items-center rounded-md px-2 py-1.5 text-sm wrap-anywhere
              aria-selected:bg-nav-active aria-selected:text-accent-readable"
            onMouseDown={event => event.preventDefault()} onMouseMove={() => setHighlight(index)} onClick={() => select(tag)}>{tag}</li>)}
        </ul>
        {!matches.length && <p role="status" className="m-0 px-3 py-2 text-sm text-muted">No matching tags</p>}
      </div>}
    </div>
  </div>;
}
