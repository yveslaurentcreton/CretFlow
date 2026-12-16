import { useEffect, useState } from 'react';
import { getVersion } from '../api/settings';

// The one place that builds addresses of the documentation, so that a guide matches the installed version: a
// released version links to its tag, a development version (0.0.0-dev, or a version that cannot be read) to main.
const repository = 'https://github.com/yveslaurentcreton/CretFlow/blob/';

const releasedVersion = /^\d+\.\d+\.\d+$/;

export type GuidePage = 'microsoft365-setup.md' | 'google-setup.md' | 'backup-and-restore.md';

export function docsBase(version: string | undefined): string {
  return version !== undefined && releasedVersion.test(version) && version !== '0.0.0' ? `${repository}v${version}/docs/` : `${repository}main/docs/`;
}

export function guideUrl(base: string, page: GuidePage, section: string | null): string {
  return section === null ? `${base}${page}` : `${base}${page}#${encodeURIComponent(section)}`;
}

let knownVersion: Promise<string | undefined> | undefined;

// The running version, asked once per page load.
function runningVersion(): Promise<string | undefined> {
  knownVersion ??= getVersion().then(
    (answer) => answer.version,
    () => {
      knownVersion = undefined;
      return undefined;
    },
  );
  return knownVersion;
}

export function useDocsBase(): string {
  const [version, setVersion] = useState<string>();

  useEffect(() => {
    let current = true;
    void runningVersion().then((answer) => current && setVersion(answer));
    return () => {
      current = false;
    };
  }, []);

  return docsBase(version);
}
