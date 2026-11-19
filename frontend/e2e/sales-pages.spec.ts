import { test, expect } from '@playwright/test';

const shots = process.env['GF_E2E_SHOTS'];

test('no telemóvel, muitos artigos ficam em páginas curtas', async ({ page }) => {
  const username = process.env['GF_E2E_USER'];
  const password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password)
    throw new Error('Configure GF_E2E_USER e GF_E2E_PASSWORD numa base de testes.');
  await page.setViewportSize({ width: 390, height: 844 });
  const suffix = Date.now().toString().slice(-6);

  await page.goto('/vendas');
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Palavra-passe', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page.getByRole('heading', { name: 'POS' })).toBeVisible();

  const csrf = await page.evaluate(
    async () => (await (await fetch('/api/auth/csrf')).json()).token,
  );
  for (let i = 1; i <= 30; i++) {
    const created = await page.request.post('/api/articles', {
      headers: { 'X-CSRF-TOKEN': csrf },
      data: {
        name: `Artigo ${suffix} ${String(i).padStart(2, '0')}`,
        price: 5,
        taxRate: 23,
        kind: 'Product',
      },
    });
    expect(created.status()).toBe(201);
  }
  await page.reload();

  const tiles = page.locator('.sales-tile');
  const pages = page.getByRole('navigation', { name: 'Páginas de artigos' });
  await expect(pages).toBeVisible();
  await expect(tiles).toHaveCount(8);
  await expect(pages.getByRole('status')).toContainText('Página 1 de');
  const height = await page.evaluate(() => document.documentElement.scrollHeight);
  expect(height).toBeLessThan(1500);
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
  if (shots) await page.screenshot({ path: `${shots}/8-paginas-telemovel.png`, fullPage: true });

  const first = await tiles.first().innerText();
  await pages.getByRole('button', { name: 'Seguinte' }).click();
  await expect(pages.getByRole('status')).toContainText('Página 2 de');
  expect(await tiles.first().innerText()).not.toBe(first);

  await tiles.first().click();
  await expect(pages.getByRole('status')).toContainText('Página 2 de');
  await expect(page.getByRole('complementary', { name: 'Artigos da venda' })).toContainText(
    `Artigo ${suffix}`,
  );

  await page.getByLabel('Procurar artigo').fill(`${suffix} 30`);
  await expect(tiles).toHaveCount(1);
  await expect(pages).toHaveCount(0);
});
