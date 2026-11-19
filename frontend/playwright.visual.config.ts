import { defineConfig, devices } from '@playwright/test';

// Deterministic visual regression suite (e2e/visual/README in the report / docs/TESTES.md).
// No backend or database: the Angular dev server serves the app and every /api/ call is answered by
// typed synthetic fixtures (e2e/visual/mock-api.ts). Unmocked calls fail the test.
const port = Number(process.env['GF_VISUAL_PORT'] ?? 4317);

export default defineConfig({
  testDir: './e2e/visual',
  testMatch: /.*\.visual\.ts$/,
  snapshotPathTemplate: '{testDir}/__screenshots__/{arg}-{projectName}-{platform}{ext}',
  outputDir: '../.local/ui-v1/test-results',
  fullyParallel: true,
  workers: process.env['GF_VISUAL_WORKERS'] ? Number(process.env['GF_VISUAL_WORKERS']) : 4,
  retries: 0,
  timeout: 30000,
  expect: {
    toHaveScreenshot: {
      // Antialiasing noise between runs on the same machine stays well below this; a changed colour
      // token, text or spacing does not. Kept small on purpose: raise it only with evidence.
      maxDiffPixelRatio: 0.002,
      threshold: 0.2,
      animations: 'disabled',
      caret: 'hide',
      scale: 'css',
    },
  },
  use: {
    baseURL: `http://127.0.0.1:${port}`,
    locale: 'pt-PT',
    timezoneId: 'Europe/Lisbon',
    colorScheme: 'light',
    reducedMotion: 'reduce',
    serviceWorkers: 'block',
    trace: 'retain-on-failure',
    screenshot: 'off',
  },
  projects: [{ name: 'msedge', use: { ...devices['Desktop Edge'], channel: 'msedge' } }],
  webServer: {
    command: `npx ng serve --port ${port} --host 127.0.0.1 --no-live-reload --no-hmr --watch=false`,
    url: `http://127.0.0.1:${port}/`,
    reuseExistingServer: !process.env['CI'],
    timeout: 180000,
    stdout: 'ignore',
    stderr: 'pipe',
  },
  reporter: [['list'], ['html', { outputFolder: '../.local/ui-v1/report', open: 'never' }]],
});
