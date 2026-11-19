import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

test('configurar gabinete, refletir o nome na navegação e conservar após recarregar', async ({
  page,
}, testInfo) => {
  const username = process.env['GF_E2E_USER'];
  const password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password) throw new Error('Configure as credenciais de uma base de teste.');
  await page.goto('/entrar');
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Palavra-passe', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await page.getByRole('link', { name: 'Configuração', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Identifique o gabinete' })).toBeVisible();
  const name = `Gabinete teste ${Date.now()}`;
  await page.getByLabel('Nome do gabinete', { exact: true }).fill(name);
  await page
    .getByRole('combobox', { name: 'Fuso horário', exact: true })
    .selectOption('Atlantic/Azores');
  await page
    .getByRole('combobox', { name: 'Formato do talão', exact: true })
    .selectOption('custom');
  await page.getByLabel('Largura do talão (mm)', { exact: true }).fill('76');
  await page.getByRole('button', { name: 'Guardar espaço de trabalho' }).click();
  await expect(page.locator('gf-alert[tone="success"]').getByRole('status')).toHaveText(
    'Espaço de trabalho guardado.',
  );
  await expect(
    page.getByRole('banner').getByRole('button', { name: `Gabinete ${name}`, exact: true }),
  ).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Nome do gabinete', { exact: true })).toHaveValue(name);
  await expect(page.getByRole('combobox', { name: 'Fuso horário', exact: true })).toHaveValue(
    'Atlantic/Azores',
  );
  await expect(page.getByRole('combobox', { name: 'Formato do talão', exact: true })).toHaveValue(
    'custom',
  );
  await expect(page.getByLabel('Largura do talão (mm)', { exact: true })).toHaveValue('76');

  await page.getByRole('link', { name: 'Caixa', exact: true }).click();
  await page.getByRole('button', { name: 'Imprimir resumo do dia', exact: true }).click();
  const ticket = page.locator('gf-thermal-ticket');
  await expect(ticket).toContainText('não regista nem substitui o fecho de caixa');
  await expect(ticket).not.toContainText('FECHO DE CAIXA DIÁRIO');
  await expect(ticket.getByRole('button', { name: 'Imprimir Talão', exact: true })).toBeEnabled();
  await page.evaluate(() => {
    document.body.dataset['printCalls'] = '0';
    window.print = () => {
      document.body.dataset['printCalls'] = String(Number(document.body.dataset['printCalls']) + 1);
    };
  });
  await ticket
    .locator('.ticket-actions')
    .getByRole('button', { name: 'Fechar', exact: true })
    .click();
  await expect(ticket).toHaveCount(0);
  expect(await page.evaluate(() => document.body.dataset['printCalls'])).toBe('0');
  await page.getByRole('button', { name: 'Imprimir resumo do dia', exact: true }).click();
  await ticket.getByRole('button', { name: 'Imprimir Talão', exact: true }).click();
  await expect.poll(() => page.evaluate(() => document.body.dataset['printCalls'])).toBe('1');
  const pdf = await page.pdf({
    path: testInfo.outputPath('talao-76mm.pdf'),
    preferCSSPageSize: true,
    printBackground: true,
  });
  const mediaBox = pdf.toString('latin1').match(/\/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)/);
  expect(mediaBox).not.toBeNull();
  expect(Number(mediaBox![1])).toBeCloseTo((76 * 72) / 25.4, 0);
  expect(Number(mediaBox![2])).toBeLessThan((297 * 72) / 25.4);
  await page.screenshot({ path: testInfo.outputPath('talao-preview.png'), fullPage: true });
  await ticket
    .locator('.ticket-actions')
    .getByRole('button', { name: 'Fechar', exact: true })
    .click();
  await page.getByRole('link', { name: 'Configuração', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Identifique o gabinete' })).toBeVisible();
  await page.evaluate(async () => {
    await Promise.all(
      document
        .getAnimations()
        .filter((animation) => animation.effect?.getTiming().iterations !== Infinity)
        .map((animation) => animation.finished.catch(() => undefined)),
    );
  });
  const accessibility = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa']).analyze();
  expect(
    accessibility.violations.map((v) => ({
      id: v.id,
      nodes: v.nodes.map((node) => ({ target: node.target, reason: node.failureSummary })),
    })),
  ).toEqual([]);
  await page.setViewportSize({ width: 390, height: 844 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await page.screenshot({ path: testInfo.outputPath('workspace-mobile.png'), fullPage: true });
});
