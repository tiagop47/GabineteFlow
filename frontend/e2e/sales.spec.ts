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
  await page.getByLabel('Palavra-passe', { exact: true }).fill(password);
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
  await expect(page.getByText(`Artigo «Creme ${suffix}» guardado.`)).toBeVisible();
  await page.getByLabel('Procurar artigo').fill(`creme ${suffix}`);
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
  const initialSummary = await (await page.request.get('/api/cash-register/summary')).json();
  const baseDrawer = Number(initialSummary.expectedCashDrawer);
  const formatAmount = (value: number) =>
    value.toLocaleString('pt-PT', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

  await page.goto('/vendas');
  await expect(page.getByText('A caixa de hoje ainda não foi aberta')).toHaveCount(0);
  await page
    .getByRole('group', { name: 'Famílias' })
    .getByRole('button', { name: `Rosto ${suffix}`, exact: true })
    .click();
  const tile = page.getByRole('button', { name: new RegExp(`^Creme ${suffix}`) });
  await tile.click();
  await tile.click();
  const basket = page.getByRole('complementary', { name: 'Artigos da venda' });
  await expect(basket.getByText('25,00')).toHaveCount(2);
  await shot(page, '4-venda');
  await basket.getByRole('button', { name: 'Finalizar' }).click();
  const pay = page.getByRole('dialog').filter({
    has: page.getByRole('heading', { name: 'Finalizar venda' }),
  });
  await expect(pay.getByText('Sem cliente (Cliente final)')).toBeVisible();
  await pay.getByRole('button', { name: 'Indicar cliente' }).click();
  const customer = page.getByRole('dialog').filter({
    has: page.getByRole('heading', { name: 'Cliente da venda' }),
  });
  await customer.getByLabel('Nome, telefone ou NIF').fill(`Cliente ${suffix}`);
  await customer.getByRole('button', { name: 'Novo cliente' }).click();
  await expect(customer.getByLabel('Nome', { exact: true })).toHaveValue(`Cliente ${suffix}`);
  await customer.getByLabel('Telemóvel').fill('912345678');
  await shot(page, '4b-novo-paciente');
  await customer.getByRole('button', { name: 'Criar e usar nesta venda' }).click();
  await expect(pay.getByText(`Cliente ${suffix}`)).toBeVisible();
  await expect(pay.getByText('O talão não serve de fatura')).toBeVisible();
  await pay.getByRole('button', { name: 'Confirmar venda' }).click();

  const ticket = page.getByRole('dialog');
  await expect(ticket.getByText('ESTE DOCUMENTO NÃO SERVE DE FATURA')).toBeVisible();
  await expect(ticket.getByText(`Creme ${suffix}`)).toBeVisible();
  await expect(ticket.getByText(`Cliente ${suffix}`)).toBeVisible();
  await shot(page, '5-talao');
  await ticket.getByRole('button', { name: 'Fechar' }).first().click();
  await expect(basket.getByText('Escolha um artigo para o adicionar.')).toBeVisible();

  await page.goto('/caixa');
  await expect(page.getByText(/Venda [0-9A-F]{8}/)).toBeVisible();
  await expect(page.getByText('Abertura de caixa', { exact: true })).toBeVisible();
  await expect(page.getByText(formatAmount(baseDrawer + 25)).first()).toBeVisible();
  await shot(page, '6-caixa');

  await page.goto('/pacientes');
  await page
    .getByLabel(/Pesquis|Procurar/)
    .first()
    .fill(`Cliente ${suffix}`);
  await page.getByRole('link', { name: new RegExp(`Cliente ${suffix}`) }).click();
  await page.getByRole('button', { name: /Compras/ }).click();
  await expect(page.getByText(`2 x Creme ${suffix}`)).toBeVisible();
  await shot(page, '6b-compras-na-ficha');

  await page.goto('/vendas/historico');
  await expect(page.getByText(`2 x Creme ${suffix}`)).toBeVisible();
  await page.getByRole('button', { name: 'Reimprimir' }).first().click();
  const reprint = page.getByRole('dialog');
  await expect(reprint.getByText('ESTE DOCUMENTO NÃO SERVE DE FATURA')).toBeVisible();
  await reprint.getByRole('button', { name: 'Fechar' }).first().click();
  await page.getByRole('button', { name: 'Anular' }).first().click();
  const voiding = page.getByRole('dialog');
  await expect(voiding.getByRole('button', { name: 'Anular venda' })).toBeDisabled();
  await voiding.getByLabel('Motivo').fill('Engano no teste');
  await voiding.getByRole('button', { name: 'Anular venda' }).click();
  await expect(page.getByText('Anulada: Engano no teste')).toBeVisible();
  await shot(page, '6c-historico');
  await page.goto('/caixa');
  await expect(page.getByText(/Anulação da venda/)).toBeVisible();
  await expect(page.getByText(formatAmount(baseDrawer)).first()).toBeVisible();

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/vendas');
  await expect(
    page
      .getByRole('group', { name: 'Famílias' })
      .getByRole('button', { name: `Rosto ${suffix}`, exact: true }),
  ).toBeVisible();
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
  await shot(page, '7-venda-telemovel');

  expect(errors).toEqual([]);
});
