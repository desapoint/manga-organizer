import { File as FileIcon, Upload } from 'lucide-react';
import { useId } from 'react';
import type { ComponentProps } from 'react';

type FileUploadProps = Omit<ComponentProps<'input'>, 'type' | 'value' | 'defaultValue' | 'onChange' | 'children'> & {
  label: string;
  files: readonly File[];
  onFilesChange: (files: File[]) => void;
  hint?: string;
};

export function FileUpload({ id, label, files, onFilesChange, hint, disabled, multiple,
  className = '', 'aria-describedby': describedBy, ...props }: FileUploadProps) {
  const fieldId = useId();
  const inputId = id ?? fieldId;
  const labelId = fieldId + '-label';
  const statusId = fieldId + '-selection';
  const hintId = fieldId + '-hint';
  const first = files[0];
  return <div className={`grid min-w-0 gap-1.5 ${className}`}>
    <label id={labelId} htmlFor={inputId} className="text-sm font-semibold">{label}</label>
    <label htmlFor={inputId} className={`flex min-h-12 min-w-0 items-center gap-2.5 rounded-lg border border-control
      bg-field py-2 ps-3 pe-2 focus-within:outline-2 focus-within:outline-offset-3 focus-within:outline-accent-readable
      ${disabled ? 'opacity-65' : 'cursor-pointer hover:border-accent'}`}>
      <input {...props} id={inputId} type="file" disabled={disabled} multiple={multiple} className="sr-only"
        aria-labelledby={labelId} aria-describedby={[statusId, hint && hintId, describedBy].filter(Boolean).join(' ')}
        onChange={event => onFilesChange(Array.from(event.target.files ?? []))} />
      <FileIcon aria-hidden="true" className="size-4 shrink-0 text-muted" />
      <span id={statusId} role="status" className={`flex min-w-0 flex-1 items-center gap-1 text-sm ${first ? 'text-ink' : 'text-muted'}`}>
        <span className="truncate" title={first?.name}>{first?.name ?? 'No file selected'}</span>
        {files.length > 1 && <span className="shrink-0 text-muted"> ({files.length - 1} more)</span>}
      </span>
      <span aria-hidden="true" className="inline-flex shrink-0 items-center gap-1.5 rounded-md border border-control px-2 py-1.5 text-xs font-semibold text-secondary">
        <Upload className="size-3.5" /> {multiple ? 'Choose files' : 'Choose file'}
      </span>
    </label>
    {hint && <p id={hintId} className="m-0 text-xs text-muted">{hint}</p>}
  </div>;
}
