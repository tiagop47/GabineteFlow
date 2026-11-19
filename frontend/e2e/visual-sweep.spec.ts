import { test, expect, Page } from '@playwright/test';

// Visual sweep for UI reviews (docs/UI-GUIDELINES.md §10: captures before/after at 390px and 1440px).
// Opt-in: GF_VISUAL_SWEEP=1, with GF_SWEEP_LABEL naming the folder (e.g. "antes", "depois"). Saved under
// GF_SWEEP_DIR (default ../.local/sweep): Playwright empties test-results/ on every run.
// Runs after the functional specs in the same disposable database, so screens show real data.
const routes = [
  'agenda',
  'hoje',
  'pacientes',
  'paciente',
  'caixa',
  'relatorios',
  'comunicacoes',
  'marcacao-online',
  'configuracao',
  'horarios',
  'meu-gabinete',
  'minhas-comunicacoes',
  'modulos',
];
const widths = [
  { name: 'desktop', width: 1440, height: 900 },
  { name: 'mobile', width: 390, height: 844 },
];

async function login(page: Page) {
  await page.goto('/entrar');
  await page.getByLabel('Utilizador', { exact: true }).fill(process.env['GF_E2E_USER']!);
  await page.getByLabel('Palavra-passe', { exact: true }).fill(process.env['GF_E2E_PASSWORD']!);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page).toHaveURL(/\/hoje$/);
}

test('capturas de todas as rotas para revisão visual', async ({ page }) => {
  test.skip(process.env['GF_VISUAL_SWEEP'] !== '1', 'Só com GF_VISUAL_SWEEP=1.');
  test.setTimeout(240000);
  const dir = `${process.env['GF_SWEEP_DIR'] || '../.local/sweep'}/${process.env['GF_SWEEP_LABEL'] || 'capturas'}`;
  // The login screen first, signed out.
  for (const size of widths) {
    await page.setViewportSize(size);
    await page.goto('/entrar');
    await page.screenshot({ path: `${dir}/entrar-${size.name}.png`, fullPage: true });
  }
  await login(page);
  for (const route of routes) {
    for (const size of widths) {
      await page.setViewportSize(size);
      if (route === 'paciente') {
        // The first patient's record: forms, history and clinical sections.
        await page.goto('/pacientes');
        const first = page.locator('a[href^="/pacientes/"]').first();
        await expect(first).toBeVisible();
        await first.click();
        await expect(page).toHaveURL(/\/pacientes\/[^/]+$/);
      } else {
        await page.goto('/' + route);
      }
      await page.waitForLoadState('networkidle');
      await page.screenshot({
        path: `${dir}/${route}-${size.name}.png`,
        fullPage: true,
      });
    }
  }
});
