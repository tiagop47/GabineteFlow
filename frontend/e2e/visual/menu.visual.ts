import { expect, test } from '@playwright/test';
import { stabilizePage } from './audit';
import { LEADER_USER } from './fixtures';
import { installMockApi } from './mock-api';

for (const role of ['leader', 'reception'] as const) {
  for (const width of [1440, 390]) {
    test(`menu simples ${role} ${width}`, async ({ page }) => {
      const api = await installMockApi(page, { role });
      await page.route('**/api/session-packs/templates', (route) => route.fulfill({ json: [] }));
      if (role === 'leader') {
        await page.route('**/api/auth/me', (route) =>
          route.fulfill({
            json: {
              ...LEADER_USER,
              activeModules: [...LEADER_USER.activeModules, 'SmartScheduling'],
            },
          }),
        );
      }
      await page.setViewportSize({ width, height: 900 });
      await page.goto('/hoje');
      await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
      if (width === 390) await page.getByRole('button', { name: 'Abrir menu' }).click();
      const nav = page.getByRole('navigation', { name: 'Navegação principal' });
      await expect(nav).toBeVisible();
      await expect(nav.locator(':scope > a')).toHaveCount(5);
      const management = nav.getByRole('button', { name: 'Gestão' });
      await expect(management).toHaveAttribute('aria-expanded', 'false');
      await stabilizePage(page);
      await page.screenshot({
        path: `../.local/captures/menu-${role}-${width}.png`,
        fullPage: false,
      });
      await management.click();
      await expect(management).toHaveAttribute('aria-expanded', 'true');
      await expect(nav.getByRole('link', { name: 'O meu gabinete' })).toBeVisible();
      if (role === 'leader' && width === 1440) {
        await page.setViewportSize({ width: 1366, height: 768 });
        const overflow = await nav.evaluate((element) => ({
          scrollHeight: element.scrollHeight,
          clientHeight: element.clientHeight,
        }));
        await test.info().attach('management-overflow-1366', {
          body: JSON.stringify(overflow),
          contentType: 'application/json',
        });
        // «Gestão» aberto pode exceder a altura (decisão do coordenador): a barra lateral tem de
        // rolar até ao último destino do grupo.
        const lastItem = nav.locator('.nav-group-items a').last();
        await lastItem.scrollIntoViewIfNeeded();
        await expect(lastItem).toBeInViewport();
        await page.setViewportSize({ width, height: 900 });
      }
      if (width === 390) await page.keyboard.press('Escape');
      await page.goto('/caixa');
      const sale = page.getByRole('link', { name: 'Nova venda', exact: true });
      await expect(sale).toBeVisible();
      await expect(sale).toHaveAttribute('href', '/vendas');
      await sale.click();
      await expect(page).toHaveURL(/\/vendas$/);
      if (width === 390) await page.getByRole('button', { name: 'Abrir menu' }).click();
      await expect(nav.locator('a[href="/caixa"]')).toHaveAttribute('aria-current', 'page');
      api.assertClean();
    });
  }
}
