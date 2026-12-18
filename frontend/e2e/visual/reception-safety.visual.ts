import { expect, test } from '@playwright/test';
import { expectNoHorizontalOverflow, runAxeAudit } from './audit';
import { LEADER_USER } from './fixtures';
import { installMockApi } from './mock-api';

test.use({ viewport: { width: 390, height: 844 } });

test('POS pede confirmação antes de sair ou mudar de gabinete', async ({ page }) => {
  const mock = await installMockApi(page);
  await page.route('**/api/session-packs/templates', (route) => route.fulfill({ json: [] }));
  let changes = 0;
  await page.route('**/api/auth/me', (route) => {
    if (route.request().headers()['x-establishment-id'] !== 'est-porto') return route.fallback();
    changes++;
    return route.fulfill({
      json: { ...LEADER_USER, clinicId: 'est-porto', clinicName: 'Clínica Tejo · Porto' },
    });
  });
  await page.goto('/vendas');
  const main = page.getByRole('main');
  const article = main.getByRole('button', { name: /Fita Neuromuscular Kinesio/ });
  await article.click();
  const cash = main.getByRole('link', { name: 'Caixa', exact: true });
  const confirm = page.getByRole('dialog', { name: 'Descartar a venda?' });
  const stay = confirm.getByRole('button', { name: 'Continuar no POS' });
  const discard = confirm.getByRole('button', { name: 'Descartar e continuar' });

  await cash.click();
  await expect(confirm).toBeVisible();
  for (const action of [stay, discard]) {
    const bounds = await action.boundingBox();
    expect(bounds?.height).toBeGreaterThanOrEqual(44);
    expect(bounds?.width).toBeGreaterThanOrEqual(44);
  }
  await expectNoHorizontalOverflow(page, 'confirmação do POS');
  expect(await runAxeAudit(page)).toEqual([]);
  await stay.click();
  await expect(page).toHaveURL(/\/vendas$/);
  await expect(main.getByRole('button', { name: 'Finalizar', exact: true }).last()).toBeEnabled();

  const switcher = page.locator('.establishment-switcher-btn');
  const porto = page.locator('[data-switcher-option][data-establishment-id="est-porto"]');
  await switcher.click();
  await porto.click();
  await expect(confirm).toBeVisible();
  expect(changes).toBe(0);
  await stay.click();
  await expect(switcher).toContainText('Lisboa');
  await expect(switcher).toBeFocused();
  await switcher.click();
  await expect(porto).toBeEnabled();
  await porto.click();
  await discard.click();
  await expect(switcher).toContainText('Porto');
  await expect(main.getByText('Escolha um artigo para o adicionar.')).toBeVisible();

  await article.click();
  await cash.click();
  await discard.click();
  await expect(page).toHaveURL(/\/caixa$/);
  mock.assertClean();
});

test('Caixa permanece utilizável quando a leitura da abertura falha', async ({ page }) => {
  const mock = await installMockApi(page);
  let openingReads = 0;
  await page.route('**/api/cash-register/opening', (route) => {
    if (++openingReads === 1) return route.fulfill({ status: 503, json: {} });
    return route.fallback();
  });
  await page.goto('/caixa');
  await expect(page.getByText('Não foi possível verificar a abertura da caixa.')).toBeVisible();
  const retry = page.getByRole('button', { name: 'Verificar abertura novamente' });
  expect((await retry.boundingBox())?.height).toBeGreaterThanOrEqual(44);
  await page.getByRole('button', { name: 'Registar movimento', exact: true }).first().click();
  const dialog = page.getByRole('dialog');
  const description = dialog.getByLabel('Descrição ou motivo');
  await expect(description).toHaveAttribute('maxlength', '200');
  expect((await description.boundingBox())?.height).toBeGreaterThanOrEqual(44);
  await expectNoHorizontalOverflow(page, 'movimento de caixa');
  expect(await runAxeAudit(page)).toEqual([]);
  await dialog.getByRole('button', { name: 'Cancelar', exact: true }).click();
  await retry.click();
  await expect(retry).toHaveCount(0);
  expect(openingReads).toBe(2);
  mock.assertClean();
});
