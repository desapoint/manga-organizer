import { Download, ExternalLink, RefreshCw } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { getCsrfToken } from './api';
import { Select } from './Select';
import { useToast } from './Toast';
import { ActionLink, Button, SectionHeader } from './ui';

const url = '/api/updates';
const channels = [
  { value: 'stable', label: 'Stable releases' },
  { value: 'prerelease', label: 'Include prereleases' },
] as const;
type Channel = typeof channels[number]['value'];
type Configuration = { channel: Channel; version: string; method: 'installer' | 'portable' | 'container'; canInstall: boolean };
type Result = {
  configuration: Configuration; channelHasReleases: boolean;
  available: { tag: string; title: string; url: string; prerelease: boolean; image: string | null } | null;
};

export function ContainerUpdateNotice() {
  const notify = useToast();
  const lastTag = useRef('');
  useEffect(() => {
    const request = new AbortController();
    let timer: number | undefined;
    async function start() {
      const settings = await fetch(url, { signal: request.signal });
      if (!settings.ok || (await settings.json() as Configuration).method !== 'container' || request.signal.aborted) return;
      timer = window.setInterval(() => void check().catch(() => {}), 60 * 60 * 1000);
      await check();
    }
    async function check() {
      const response = await fetch(url + '/check', { signal: request.signal });
      if (!response.ok) return;
      const result = await response.json() as Result;
      if (!request.signal.aborted && result.available && result.available.tag !== lastTag.current) {
        lastTag.current = result.available.tag;
        notify('info', `Manga Organizer ${result.available.tag} is available for this container.`,
          { href: '/settings', label: 'Open software updates' });
      }
    }
    void start().catch(() => {});
    return () => {
      request.abort();
      window.clearInterval(timer);
    };
  }, [notify]);
  return null;
}

export function SoftwareUpdates({ onSignedOut }: { onSignedOut: () => void }) {
  const [configuration, setConfiguration] = useState<Configuration>();
  const [result, setResult] = useState<Result>();
  const [error, setError] = useState('');
  const [activity, setActivity] = useState<'saving' | 'checking' | 'installing'>();
  const notify = useToast();

  useEffect(() => {
    const request = new AbortController();
    async function load() {
      const response = await fetch(url, { signal: request.signal });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const settings = await response.json() as Configuration;
      if (!request.signal.aborted) setConfiguration(settings);
    }
    void load().catch(() => { if (!request.signal.aborted) setError('Could not load the update settings.'); });
    return () => request.abort();
  }, [onSignedOut]);

  async function saveChannel(channel: Channel) {
    if (!configuration) return;
    setError('');
    setActivity('saving');
    try {
      const response = await fetch(url + '/channel', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() },
        body: JSON.stringify({ channel }),
      });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      setConfiguration({ ...configuration, channel });
      setResult(undefined);
      notify('success', 'Update channel saved.');
    } catch {
      setError('Could not save the update channel.');
    } finally {
      setActivity(undefined);
    }
  }

  async function check() {
    setError('');
    setActivity('checking');
    try {
      const response = await fetch(url + '/check');
      if (response.status === 401) return onSignedOut();
      if (!response.ok) throw new Error();
      const update = await response.json() as Result;
      setConfiguration(update.configuration);
      setResult(update);
    } catch {
      setResult(undefined);
      setError('Could not check GitHub Releases. Try again later.');
    } finally {
      setActivity(undefined);
    }
  }

  async function install() {
    const tag = result?.available?.tag;
    if (!tag) return;
    setError('');
    setActivity('installing');
    try {
      const response = await fetch(url + '/install', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': await getCsrfToken() },
        body: JSON.stringify({ tag }),
      });
      if (response.status === 401) return onSignedOut();
      if (!response.ok) {
        const details = await response.json().catch(() => null);
        throw new Error(details?.message ?? 'Could not stage the update.');
      }
      const { method } = await response.json() as { method: Configuration['method'] };
      notify('success', method === 'installer' ? 'Setup opened on the server PC.' : 'Update verified. The server is restarting.');
      setResult(undefined);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Could not stage the update.');
    } finally {
      setActivity(undefined);
    }
  }

  const available = result?.available;
  return <section className="surface grid content-start gap-4 p-4 sm:p-5" aria-labelledby="software-updates">
    <SectionHeader id="software-updates" title="Software updates" />
    {configuration && <p className="m-0 text-sm text-muted">Installed version {configuration.version}</p>}
    <div className="flex flex-wrap items-end gap-2">
      <Select label="Update channel" className="w-56 max-w-full" options={channels} value={configuration?.channel ?? 'stable'}
        disabled={!configuration || !!activity} onChange={channel => void saveChannel(channel)} />
      <Button variant="secondary" icon={RefreshCw} disabled={!configuration || !!activity} onClick={() => void check()}>
        {activity === 'checking' ? 'Checking…' : 'Check for updates'}
      </Button>
    </div>
    {error && <p role="alert" className="m-0 text-sm text-danger">{error}</p>}
    {result && !available && <p role="status" className="m-0 text-sm text-muted">
      {result.channelHasReleases ? 'You’re up to date on this channel.' : 'No release is available for this build on the selected channel.'}
    </p>}
    {available && <div className="grid gap-2 rounded-lg border border-line bg-inset p-3">
      <p role="status" className="m-0 font-semibold">Update available · {available.tag}</p>
      {configuration?.method === 'container' && available.image && <>
        <p className="m-0 text-sm text-muted">Use this image in the Unraid container’s Repository field or Docker Compose’s image setting. Keep the existing configuration volume.</p>
        <code className="select-all text-sm wrap-anywhere">{available.image}</code>
      </>}
      {configuration?.method === 'installer' && !configuration.canInstall &&
        <p className="m-0 text-sm text-muted">Open Settings from the Windows server’s loopback address to start setup.</p>}
      <div className="action-row">
        {configuration?.canInstall && <Button icon={Download} disabled={!!activity} onClick={() => void install()}>
          {activity === 'installing' ? 'Downloading and verifying…' : configuration.method === 'installer' ? 'Open update installer' : 'Install and restart'}
        </Button>}
        <ActionLink variant="secondary" icon={ExternalLink} href={available.url} target="_blank" rel="noreferrer">Release notes</ActionLink>
      </div>
    </div>}
  </section>;
}
