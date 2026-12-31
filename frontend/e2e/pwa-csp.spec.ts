import { expect, test } from '@playwright/test';

test('refreshes the legacy offline response before serving offline navigations', async ({
  page,
  context,
}) => {
  await page.goto('/offline.html');
  await page.evaluate(async () => {
    const legacy = await caches.open('gabineteflow-static-v1');
    await legacy.put('/offline.html', new Response('Legacy offline response'));
    await navigator.serviceWorker.register('/sw.js', { scope: '/' });
    await navigator.serviceWorker.ready;
  });
  await page.waitForFunction(() => navigator.serviceWorker.controller?.state === 'activated');

  const cached = await page.evaluate(async () => {
    const keys = await caches.keys();
    const cache = await caches.open('gabineteflow-static-v2');
    const offline = await cache.match('/offline.html');
    return { keys, policy: offline?.headers.get('Content-Security-Policy') };
  });
  expect(cached.keys).toContain('gabineteflow-static-v2');
  expect(cached.keys).not.toContain('gabineteflow-static-v1');
  expect(cached.policy).toMatch(/style-src 'self' 'sha256-[^']+'/);
  expect(cached.policy).not.toContain('unsafe-inline');

  await context.setOffline(true);
  try {
    const response = await page.goto('/entrar');
    expect(response?.fromServiceWorker()).toBe(true);
    await expect(page.getByRole('heading', { name: 'Sem ligação à Internet' })).toBeVisible();
    expect(
      await page.locator('style').evaluate((style) => (style as HTMLStyleElement).sheet !== null),
    ).toBe(true);
  } finally {
    await context.setOffline(false);
  }
});
