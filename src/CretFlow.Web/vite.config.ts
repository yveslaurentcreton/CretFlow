import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The API serves the production build from its web root (`npm run build`
// before `dotnet publish`). The development server forwards the API to the
// API's development port; production has no proxy.
const apiDevelopmentUrl = 'http://localhost:5180';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../CretFlow.Api/wwwroot',
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api': apiDevelopmentUrl,
    },
    // Tests compare the screens with pages of docs/, which they import with `?raw`. A file outside this folder is
    // otherwise readable only through the analysis of the test that imports it, and Vitest's module cache skips that
    // analysis for an unchanged test: after a change of the page the test stopped with "Denied ID".
    fs: {
      allow: ['.', '../../docs'],
    },
  },
  test: {
    environment: 'jsdom',
    restoreMocks: true,
    unstubGlobals: true,
    setupFiles: ['src/test/setup.ts'],
  },
});
