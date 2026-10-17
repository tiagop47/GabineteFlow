import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

test('configurar gabinete, refletir o nome na navegação e conservar após recarregar', async ({
  page,
}) => {
  const username = process.env['GF_E2E_USER'];
  const password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password) throw new Error('Configure as credenciais de uma base de teste.');
  await page.goto('/entrar');
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await page.getByRole('link', { name: 'Configuração', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Identifique o gabinete' })).toBeVisible();
  const name = `Gabinete teste ${Date.now()}`;
  await page.getByLabel('Nome do gabinete', { exact: true }).fill(name);
  await page
    .getByRole('combobox', { name: 'Fuso horário', exact: true })
    .selectOption('Atlantic/Azores');
  await page.getByRole('button', { name: 'Guardar espaço de trabalho' }).click();
  await expect(page.locator('.success[role="status"]')).toHaveText('Espaço de trabalho guardado.');
  await expect(page.locator('.clinic-label')).toContainText(name);
  await page.reload();
  await expect(page.getByLabel('Nome do gabinete', { exact: true })).toHaveValue(name);
  await expect(page.getByRole('combobox', { name: 'Fuso horário', exact: true })).toHaveValue(
    'Atlantic/Azores',
  );
  const accessibility = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa']).analyze();
  expect(accessibility.violations.map((v) => v.id)).toEqual([]);
  await page.setViewportSize({ width: 390, height: 844 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await page.screenshot({ path: 'test-results/workspace-mobile.png', fullPage: true });
});
