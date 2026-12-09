import { defineConfig, devices } from '@playwright/test';
import { port } from './compose.mjs';

// Runs against the built image, started with the compose example. Build the image first:
//   docker buildx build --load -t cretflow:e2e ../..
export default defineConfig({
  testDir: '.',
  testMatch: '*.spec.mjs',
  globalSetup: './global-setup.mjs',
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  reporter: 'list',
  use: {
    baseURL: `http://localhost:${port}`,
    trace: 'retain-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
});
