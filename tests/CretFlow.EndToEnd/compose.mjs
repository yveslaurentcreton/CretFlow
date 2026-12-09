import { execFileSync } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const project = 'cretflow-e2e';
const files = [path.join(here, '..', '..', 'compose.yaml'), path.join(here, 'compose.e2e.yaml')];

export const image = process.env.CRETFLOW_IMAGE ?? 'cretflow:e2e';
export const port = process.env.CRETFLOW_E2E_PORT ?? '18080';

// Runs `docker compose` on the compose example with the end-to-end overlay, in a project of its own.
export function compose(...args) {
  execFileSync('docker', ['compose', '--project-name', project, ...files.flatMap((file) => ['--file', file]), ...args], {
    stdio: 'inherit',
    env: { ...process.env, CRETFLOW_IMAGE: image, CRETFLOW_E2E_PORT: port },
  });
}

export function imageVersion() {
  return execFileSync('docker', ['image', 'inspect', '--format', '{{ index .Config.Labels "org.opencontainers.image.version" }}', image], {
    encoding: 'utf8',
  }).trim();
}
