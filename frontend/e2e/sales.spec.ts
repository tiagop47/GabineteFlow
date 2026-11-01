import { test, expect, type Page } from '@playwright/test';

const shots = process.env['GF_E2E_SHOTS'];

async function shot(page: Page, name: string) {
  if (shots) await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true });
}

async function login(page: Page) {
  const username = process.env['GF_E2E_USER'];
  const password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password)
    throw new Error('Configure GF_E2E_USER e GF_E2E_PASSWORD numa base de testes.');
  await page.goto('/caixa');
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page).not.toHaveURL(/entrar/);
}

test('abrir a caixa, criar artigos, vender e ver o saldo da gaveta', async ({ page }) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  const suffix = Date.now().toString().slice(-6);
  await login(page);

  await page.goto('/artigos');
  await page.getByLabel('Nome da família').fill(`Rosto ${suffix}`);
  await page.getByRole('button', { name: 'Adicionar família' }).click();
  await expect(page.getByRole('listitem').filter({ hasText: `Rosto ${suffix}` })).toBeVisible();

  await page.getByRole('button', { name: 'Novo artigo' }).click();
  const form = page.getByRole('dialog');
  await form.getByLabel('Nome', { exact: true }).fill(`Creme ${suffix}`);
  await form.getByLabel('Preço com IVA (€)').fill('12.50');
  await form.getByLabel('Família').selectOption({ label: `Rosto ${suffix}` });
  await shot(page, '1-novo-artigo');
  await form.getByRole('button', { name: 'Guardar' }).click();
  await expect(page.getByRole('cell', { name: `Creme ${suffix}` })).toBeVisible();
  await shot(page, '2-artigos');

  await page.goto('/caixa');
  await expect(page.getByText('A caixa de hoje ainda não foi aberta')).toBeVisible();
  await page.getByRole('button', { name: 'Abrir caixa' }).click();
  const opening = page.getByRole('dialog');
  await opening.getByLabel('Dinheiro na gaveta (€)').fill('20');
  await shot(page, '3-abrir-caixa');
  await opening.getByRole('button', { name: 'Confirmar abertura' }).click();
  await expect(page.getByText('Caixa aberta.')).toBeVisible();
  await expect(page.getByText('A caixa de hoje ainda não foi aberta')).toHaveCount(0);

  await page.goto('/vendas');
  await expect(page.getByText('A caixa de hoje ainda não foi aberta')).toHaveCount(0);
  await page.getByRole('button', { name: `Rosto ${suffix}` }).click();
  const tile = page.getByRole('button', { name: new RegExp(`^Creme ${suffix}`) });
  await tile.click();
  await tile.click();
  const basket = page.getByRole('complementary', { name: 'Artigos da venda' });
  await expect(basket.getByText('25,00')).toHaveCount(2);
  await shot(page, '4-venda');
  await basket.getByRole('button', { name: 'Finalizar' }).click();
  const pay = page.getByRole('dialog');
  await expect(pay.getByText('O talão não serve de fatura')).toBeVisible();
  await pay.getByRole('button', { name: 'Confirmar venda' }).click();

  const ticket = page.getByRole('dialog');
  await expect(ticket.getByText('ESTE DOCUMENTO NÃO SERVE DE FATURA')).toBeVisible();
  await expect(ticket.getByText(`Creme ${suffix}`)).toBeVisible();
  await shot(page, '5-talao');
  await ticket.getByRole('button', { name: 'Fechar' }).first().click();
  await expect(basket.getByText('Toque num artigo para o adicionar.')).toBeVisible();

  await page.goto('/caixa');
  await expect(page.getByText(/Venda [0-9A-F]{8}/)).toBeVisible();
  await expect(page.getByText('Abertura de caixa', { exact: true })).toBeVisible();
  await expect(page.getByText('45,00').first()).toBeVisible();
  await shot(page, '6-caixa');

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/vendas');
  await expect(page.getByRole('button', { name: `Rosto ${suffix}` })).toBeVisible();
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
  await shot(page, '7-venda-telemovel');

  expect(errors).toEqual([]);
});
