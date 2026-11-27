import { expect, test } from '@playwright/test';
import { mkdir } from 'node:fs/promises';
import { installMockApi } from './mock-api';

test.use({ viewport: { width: 1024, height: 768 } });

test('caixa e fecho cabem com o menu aberto a 1024 px', async ({ page }) => {
  const api = await installMockApi(page);
  await mkdir('../.local/captures', { recursive: true });
  await page.goto('/caixa');
  await expect(page.getByRole('columnheader', { name: 'Ações' })).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Navegação principal' })).toBeVisible();
  const table = page.locator('#movements-panel table');
  expect(
    await table.evaluate((element) => element.scrollWidth <= element.parentElement!.clientWidth),
  ).toBe(true);
  const print = page.getByRole('button', { name: 'Imprimir talão', exact: true }).first();
  await print.scrollIntoViewIfNeeded();
  await expect(print).toBeInViewport();
  await page.evaluate(() => window.scrollTo(0, 0));
  await page.screenshot({ path: '../.local/captures/caixa-1024.png', fullPage: true });
  await page.getByRole('link', { name: 'Fechar caixa', exact: true }).click();
  await expect(page).toHaveURL(/\/relatorios$/);
  // Read an explicitly open day so the warning is captured before any submission.
  await page.route('**/api/reports/blind-close/*', (route) => route.fulfill({ json: null }));
  await page.reload();
  const warning = page.getByText('Isto fecha o dia; para corrigir é preciso o líder reabrir.');
  await expect(warning).toBeVisible();
  await expect(
    page.getByRole('button', { name: 'Conferir e gerar relatório de fecho' }),
  ).toBeDisabled();
  await page.screenshot({ path: '../.local/captures/fecho-caixa-1024.png', fullPage: true });
  await page.route('**/api/session-packs/templates', (route) => route.fulfill({ json: [] }));
  await page.goto('/vendas');
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await page.screenshot({ path: '../.local/captures/vendas-1024.png', fullPage: true });
  api.assertClean();
});

test('avisa de uma revisão publicada e conserva o rascunho ao atualizar', async ({ page }) => {
  await installMockApi(page);
  await mkdir('../.local/captures', { recursive: true });
  await page.route('**/relatorios', async (route) => {
    if (!route.request().isNavigationRequest()) return route.continue();
    const response = await route.fetch();
    await route.fulfill({
      response,
      body: (await response.text()).replace(
        '</head>',
        '<meta name="gf-revision" content="loaded"></head>',
      ),
    });
  });
  await page.route('**/health/live', (route) => route.fulfill({ json: { revision: 'published' } }));
  await page.route('**/api/reports/blind-close/*', (route) => route.fulfill({ json: null }));
  await page.goto('/relatorios');
  await expect(page.getByText('Nova versão disponível —')).toBeVisible();
  const description = page.locator('[formControlName="notes"]');
  await description.fill('Rascunho sintético');
  await page.getByRole('button', { name: 'Atualizar', exact: true }).click();
  await expect(page.getByText('Guarde ou descarte as alterações', { exact: false })).toBeVisible();
  await expect(description).toHaveValue('Rascunho sintético');
  await page.screenshot({ path: '../.local/captures/atualizacao-app-1024.png', fullPage: true });
});
