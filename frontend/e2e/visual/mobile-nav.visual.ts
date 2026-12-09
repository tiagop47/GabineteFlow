import { expect, test } from '@playwright/test';
import { expectNoHorizontalOverflow, runAxeAudit } from './audit';
import { installMockApi } from './mock-api';

test.use({ hasTouch: true, reducedMotion: 'no-preference', viewport: { width: 390, height: 760 } });

test('a gaveta móvel distingue gestos horizontais de scroll', async ({ page }) => {
  const api = await installMockApi(page, { role: 'leader' });
  await page.goto('/hoje');
  await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Navegação rápida' })).toHaveCount(0);
  await expectNoHorizontalOverflow(page, 'gaveta fechada a 390 px');

  const menu = page.locator('.topbar .menu-button');
  const sidebar = page.locator('#main-navigation');
  const cdp = await page.context().newCDPSession(page);

  async function capture(name: string) {
    const path = test.info().outputPath(`${name}.png`);
    await page.screenshot({ path, animations: 'disabled' });
    await test.info().attach(name, { path, contentType: 'image/png' });
  }

  async function drag(start: { x: number; y: number }, ...moves: { x: number; y: number }[]) {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [start] });
    for (const point of moves) {
      await cdp.send('Input.dispatchTouchEvent', {
        type: 'touchMove',
        touchPoints: [point],
      });
    }
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  }

  async function swipe(x: number, y: number, dx: number, dy: number) {
    await drag(
      { x, y },
      ...[0.25, 0.5, 0.75, 1].map((fraction) => ({ x: x + dx * fraction, y: y + dy * fraction })),
    );
  }

  await capture('gaveta-fechada-390');
  const button = (await menu.boundingBox())!;
  expect(button.width).toBeGreaterThanOrEqual(48);
  expect(button.height).toBeGreaterThanOrEqual(48);
  const switcher = (await page.locator('.establishment-switcher-btn').boundingBox())!;
  expect(switcher.height).toBeGreaterThanOrEqual(48);
  const menuX = button.x + button.width / 2;
  const menuY = button.y + button.height / 2;
  await swipe(menuX, menuY, 15, 90);
  await expect(menu).toHaveAttribute('aria-expanded', 'false');
  await swipe(button.x + button.width - 4, menuY, -50, 0);
  await expect(menu).toHaveAttribute('aria-expanded', 'false');
  await swipe(30, menuY + 140, 90, 0);
  await expect(menu).toHaveAttribute('aria-expanded', 'false');
  await swipe(menuX, menuY, 90, 0);
  await expect(sidebar).toHaveAttribute('aria-modal', 'true');
  await expect(sidebar).toBeInViewport({ ratio: 0.99 });

  const pos = sidebar.getByRole('link', { name: 'POS', exact: true });
  await expect(pos).toBeFocused();
  // brand-700 ring on the tonal POS link.
  await expect(pos).toHaveCSS('outline-color', 'rgb(40, 85, 72)');
  await expect(pos).toHaveCSS('outline-offset', '-2px');
  const close = (await sidebar.getByRole('button', { name: 'Fechar menu' }).boundingBox())!;
  expect(close.width).toBeGreaterThanOrEqual(48);
  expect(close.height).toBeGreaterThanOrEqual(48);
  for (const target of await sidebar.locator('.main-nav :is(a, button):visible').all()) {
    expect((await target.boundingBox())!.height).toBeGreaterThanOrEqual(48);
  }
  expect(await runAxeAudit(page)).toEqual([]);
  await capture('gaveta-aberta-390');

  await page.setViewportSize({ width: 390, height: 510 });
  const nav = sidebar.getByRole('navigation');
  await nav.getByRole('button', { name: 'Catálogo e equipa' }).click();
  await nav.evaluate((element) => (element.scrollTop = 0));
  const navBox = (await nav.boundingBox())!;
  const x = navBox.x + navBox.width / 2;
  const y = navBox.y + navBox.height - 24;
  await drag({ x, y }, { x, y: y - 22 }, { x, y: y - 45 }, { x: x - 120, y: y - 60 });
  await expect.poll(() => nav.evaluate((element) => element.scrollTop)).toBeGreaterThan(0);
  await expect(sidebar).toHaveAttribute('aria-modal', 'true');
  await page.setViewportSize({ width: 390, height: 760 });
  await pos.scrollIntoViewIfNeeded();
  const posBox = (await pos.boundingBox())!;
  const posX = posBox.x + posBox.width / 2;
  const posY = posBox.y + posBox.height / 2;
  await swipe(posX, posY, 90, 0);
  await expect(sidebar).toHaveAttribute('aria-modal', 'true');
  await swipe(posX, posY, -90, 0);
  await expect(sidebar).toBeHidden();
  await expect(menu).toBeFocused();
  await expect(page).toHaveURL(/\/hoje$/);

  await cdp.send('Emulation.setSafeAreaInsetsOverride', { insets: { bottom: 24 } });
  await expect(sidebar).toHaveCSS('padding-bottom', '36px');
  await expect(page.locator('.app-footer')).toHaveCSS('padding-bottom', '34px');

  await page.setViewportSize({ width: 1440, height: 900 });
  // The override is a phone simulation; a desktop window has no safe-area inset.
  await cdp.send('Emulation.setSafeAreaInsetsOverride', {
    insets: { top: 0, bottom: 0, left: 0, right: 0 },
  });
  await expect(menu).toBeHidden();
  await expect(nav).toBeVisible();
  await expect(sidebar).toHaveCSS('padding-bottom', '12px');
  await capture('menu-desktop-1440');
  api.assertClean();
});

test('a gaveta recupera o foco ao regressar ao modo compacto', async ({ page }) => {
  const api = await installMockApi(page, { role: 'leader' });
  await page.setViewportSize({ width: 768, height: 900 });
  await page.goto('/hoje');
  const sidebar = page.locator('#main-navigation');
  const pos = sidebar.getByRole('link', { name: 'POS', exact: true });
  await page.getByRole('button', { name: 'Abrir menu' }).click();
  await expect(pos).toBeFocused();

  await page.setViewportSize({ width: 1024, height: 900 });
  await expect(sidebar).not.toHaveAttribute('aria-modal', 'true');
  await page.locator('#main').focus();
  await expect(page.locator('#main')).toBeFocused();

  await page.setViewportSize({ width: 768, height: 900 });
  await expect(sidebar).toHaveAttribute('aria-modal', 'true');
  await expect(pos).toBeFocused();
  api.assertClean();
});

test('o menu e a barra de ações do POS respondem ao toque', async ({ page }) => {
  const api = await installMockApi(page, { role: 'leader' });
  await page.route('**/api/session-packs/templates', (route) => route.fulfill({ json: [] }));
  await page.goto('/hoje');
  const menu = page.getByRole('button', { name: 'Abrir menu' });
  const sidebar = page.locator('#main-navigation');
  const pos = sidebar.getByRole('link', { name: 'POS', exact: true });
  await menu.tap();
  await expect(sidebar).toHaveAttribute('aria-modal', 'true');
  await pos.tap();
  await expect(page).toHaveURL(/\/vendas$/);
  await expect(menu).toHaveAttribute('aria-expanded', 'false');
  await page.getByRole('button', { name: /Banda Elástica de Resistência/ }).tap();
  const salesBar = page.getByRole('region', { name: 'Resumo rápido do cesto' });
  await expect(salesBar).toBeInViewport();
  const bottom = await salesBar.evaluate((element) =>
    Number.parseFloat(getComputedStyle(element).bottom),
  );
  expect(bottom).toBe(8);
  await salesBar.getByRole('button', { name: 'Cobrar' }).tap();
  await expect(page.getByRole('dialog', { name: 'Finalizar venda' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog', { name: 'Finalizar venda' })).toBeHidden();

  for (const width of [1024, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    await expect(menu).toBeHidden();
    await expect(sidebar.getByRole('navigation')).toBeVisible();
    await expect(salesBar).toBeHidden();
  }
  api.assertClean();
});
