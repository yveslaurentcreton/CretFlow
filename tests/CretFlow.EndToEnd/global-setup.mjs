import { compose } from './compose.mjs';

// A fresh start: the volumes of an earlier run are removed first. `--wait` returns once the health check passes.
export default function globalSetup() {
  compose('down', '--volumes', '--remove-orphans');
  compose('up', '--detach', '--wait');
  return () => compose('down', '--volumes', '--remove-orphans');
}
