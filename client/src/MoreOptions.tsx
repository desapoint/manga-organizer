import { EllipsisVertical } from 'lucide-react';
import type { LucideIcon } from 'lucide-react';
import { useId, useLayoutEffect, useRef, useState } from 'react';
import type { KeyboardEvent } from 'react';
import { Button } from './ui';
import { WebLink } from './navigation';

export type MoreOption = { label: string; icon?: LucideIcon } &
  ({ href: string; onSelect?: never } | { href?: never; onSelect: () => void });

export function MoreOptions({ label = 'More options', variant = 'ghost', options }: {
  label?: string; variant?: 'ghost' | 'secondary'; options: MoreOption[];
}) {
  const id = useId();
  const root = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false);

  useLayoutEffect(() => {
    if (!open) return;
    function place() {
      const element = menu.current;
      const anchor = trigger.current?.getBoundingClientRect();
      if (!element || !anchor) return;
      const margin = 12;
      element.style.translate = 'none';
      const bounds = element.getBoundingClientRect();
      const left = Math.max(margin, Math.min(bounds.left, window.innerWidth - bounds.width - margin));
      const above = bounds.bottom > window.innerHeight - margin && anchor.top >= bounds.height + margin;
      if (above) element.style.translate = `${left - bounds.left}px ${anchor.top - bounds.bottom - 4}px`;
      else element.style.translate = `${left - bounds.left}px`;
    }
    function outside(event: PointerEvent) {
      if (event.target instanceof Node && !root.current?.contains(event.target)) setOpen(false);
    }
    place();
    menu.current?.querySelector<HTMLElement>('[role="menuitem"]')?.focus({ preventScroll: true });
    window.addEventListener('resize', place);
    document.addEventListener('pointerdown', outside);
    return () => {
      window.removeEventListener('resize', place);
      document.removeEventListener('pointerdown', outside);
    };
  }, [open]);

  function close() {
    setOpen(false);
    trigger.current?.focus({ preventScroll: true });
  }

  function navigate(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      close();
      return;
    }
    const keys = ['ArrowDown', 'ArrowUp', 'Home', 'End'];
    if (!keys.includes(event.key)) return;
    const items = Array.from(menu.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? []);
    if (!items.length) return;
    event.preventDefault();
    const current = items.indexOf(document.activeElement as HTMLElement);
    const offset = event.key === 'ArrowDown' ? 1 : -1;
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? items.length - 1 :
      (current + offset + items.length) % items.length;
    items[next]?.focus();
  }

  return <div ref={root} className="relative shrink-0" onBlur={event => {
    if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
  }}>
    <Button ref={trigger} variant={variant} icon={EllipsisVertical} className="size-11 px-0 py-0"
      aria-label={label} title={label} aria-haspopup="menu" aria-expanded={open} aria-controls={open ? id : undefined}
      onClick={() => setOpen(value => !value)} onKeyDown={event => {
        if (event.key === 'ArrowDown') { event.preventDefault(); setOpen(true); }
      }} />
    {open && <div ref={menu} id={id} role="menu" aria-label={label} onKeyDown={navigate}
      className="absolute end-0 top-full z-20 mt-1 grid max-h-[calc(100dvh-1.5rem)] w-max max-w-[calc(100vw-1.5rem)] gap-0.5 overflow-auto rounded-xl border border-control bg-elevated p-1.5 shadow-lg">
      {options.map(({ label: name, icon: Icon, href, onSelect }) => {
        const style = 'flex min-h-10 w-full cursor-pointer items-center gap-2 rounded-md border-0 bg-transparent p-2 text-start text-sm text-ink no-underline hover:bg-nav-hover';
        const content = <>
          <span className="min-w-0 flex-1 wrap-anywhere">{name}</span>
          {Icon && <Icon aria-hidden="true" className="size-4 shrink-0 text-muted" />}
        </>;
        return href ? <WebLink key={name} role="menuitem" tabIndex={-1} href={href} className={style} onClick={close}>{content}</WebLink> :
          <button key={name} type="button" role="menuitem" tabIndex={-1} className={style}
            onClick={() => { close(); onSelect?.(); }}>{content}</button>;
      })}
    </div>}
  </div>;
}
