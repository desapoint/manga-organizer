import { useState } from 'react';
import { getCsrfToken } from './api';
import { SeriesCoverPicker } from './SeriesCoverPicker';
import type { CoverPickerProps } from './SeriesCoverPicker';
import { Button } from './ui';

const maxImageBytes = 8 * 1024 * 1024;

export function SeriesCoverEditor({ allowUpload = true, ...props }: CoverPickerProps & { allowUpload?: boolean }) {
  const { url, published, onSaved, onSignedOut } = props;
  const [revision, setRevision] = useState(() => Date.now());
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const scope = '?published=' + String(!!published);

  async function uploadCover(image: File) {
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const headers = { 'X-CSRF-Token': await getCsrfToken() };
      const response = await fetch(url + '/cover-upload' + scope, { method: 'PUT', headers, body: image });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const failure = await response.json().catch(() => null) as { message?: string } | null;
        throw new Error(failure?.message ?? 'Could not save the series cover. Reload the cover options and try again.');
      }
      setFile(null);
      setRevision(value => value + 1);
      setNotice('Series cover saved.');
      onSaved();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not save the series cover.');
    } finally {
      setBusy(false);
    }
  }

  return <div className="grid gap-3 py-2">
    <SeriesCoverPicker key={revision} {...props} />
    {allowUpload && <div className="grid gap-2 border-t border-line pt-3">
      <label className="grid min-w-0 gap-1 text-sm">Upload a cover
        <input key={revision} type="file" accept="image/jpeg,image/png,image/webp" disabled={busy}
          className="min-w-0" onChange={event => {
            const image = event.target.files?.[0] ?? null;
            setFile(image && image.size <= maxImageBytes ? image : null);
            setError(image && image.size > maxImageBytes ? 'Choose an image up to 8 MiB.' : '');
          }} />
      </label>
      <Button variant="secondary" className="justify-self-start" disabled={busy || !file}
        onClick={() => { if (file) void uploadCover(file); }}>Upload and use cover</Button>
      {notice && <p role="status" className="m-0 text-sm text-muted">{notice}</p>}
      {error && <p role="alert" className="m-0 text-sm text-danger">{error}</p>}
    </div>}
  </div>;
}
