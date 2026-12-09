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
  execFileSync('docker', composeArgs(args), { stdio: 'inherit', env: composeEnv() });
}

// The setup code as the owner finds it: in the container log, in the line of the category that announces it.
export function setupCode() {
  const log = execFileSync('docker', composeArgs(['logs', '--no-log-prefix', 'cretflow']), { encoding: 'utf8', env: composeEnv() });
  const announcements = log
    .split('\n')
    .filter((line) => line.startsWith('{'))
    .map((line) => JSON.parse(line))
    .filter((entry) => entry.Category === 'CretFlow.SetupCode');
  if (announcements.length !== 1) {
    throw new Error(`Expected one setup code in the container log, found ${announcements.length}.`);
  }

  return announcements[0].State.SetupCode;
}

function composeArgs(args) {
  return ['compose', '--project-name', project, ...files.flatMap((file) => ['--file', file]), ...args];
}

function composeEnv() {
  return { ...process.env, CRETFLOW_IMAGE: image, CRETFLOW_E2E_PORT: port };
}

export function imageVersion() {
  return execFileSync('docker', ['image', 'inspect', '--format', '{{ index .Config.Labels "org.opencontainers.image.version" }}', image], {
    encoding: 'utf8',
  }).trim();
}
