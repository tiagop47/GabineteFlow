import { expect, test } from '@playwright/test';
import { expectNoHorizontalOverflow, runAxeAudit, VISUAL_VIEWPORTS } from './audit';
import { ONLINE_BOOKING_PROFILE_FIXTURE, ONLINE_BOOKING_SETTINGS_FIXTURE } from './fixtures';
import { installMockApi } from './mock-api';

test('sincroniza o separador e mantém o foco do teclado no percurso interno', async ({
  context,
  page,
}) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  await installMockApi(page, { role: 'leader' });
  await page.goto('/marcacao-online?tab=invalido&origem=teste');
  const rules = page.getByRole('tab', { name: 'Regras e privacidade' });
  const team = page.getByRole('tab', { name: 'Serviços e equipa' });
  const home = page.getByRole('tab', { name: 'Página pública' });
  await expect(rules).toHaveAttribute('aria-selected', 'true');
  await expect(page.getByRole('tabpanel')).toHaveCount(1);
  await expect(page.getByRole('link', { name: 'Ver página pública' })).toHaveAttribute(
    'href',
    /\/g\/clinica-tejo$/,
  );
  await page.getByRole('button', { name: 'Copiar link' }).click();
  await expect
    .poll(() => page.evaluate(() => navigator.clipboard.readText()))
    .toMatch(/\/marcar\/clinica-tejo$/);

  await rules.focus();
  await rules.press('ArrowRight');
  await expect(team).toBeFocused();
  await team.press('Enter');
  await expect(team).toHaveAttribute('aria-selected', 'true');
  await expect(page).toHaveURL(/tab=servicos-equipa/);
  expect(new URL(page.url()).searchParams.get('origem')).toBe('teste');
  await expect(team).toBeFocused();

  await home.click();
  await expect(page).toHaveURL(/tab=pagina-publica/);
  await page.goBack();
  await expect(team).toHaveAttribute('aria-selected', 'true');
  await page.goForward();
  await expect(home).toHaveAttribute('aria-selected', 'true');
  await page.reload();
  await expect(home).toHaveAttribute('aria-selected', 'true');
});

test('mantém os rascunhos e grava serviços com as regras e o perfil separadamente', async ({
  page,
}) => {
  await installMockApi(page, { role: 'leader' });
  const writes: { endpoint: string; body: Record<string, unknown> }[] = [];
  for (const [endpoint, response] of [
    ['settings', ONLINE_BOOKING_SETTINGS_FIXTURE],
    ['profile', ONLINE_BOOKING_PROFILE_FIXTURE],
  ] as const) {
    await page.route(`**/api/online-booking/${endpoint}`, async (route) => {
      if (route.request().method() !== 'PUT') return route.fallback();
      const body = route.request().postDataJSON() as Record<string, unknown>;
      writes.push({ endpoint, body });
      await route.fulfill({ json: { ...response, ...body, version: response.version + 1 } });
    });
  }
  await page.goto('/marcacao-online');
  const tab = (name: string) => page.getByRole('tab', { name });
  const panel = page.getByRole('tabpanel');
  const rules = tab('Regras e privacidade');
  const team = tab('Serviços e equipa');
  const home = tab('Página pública');
  const news = tab('Novidades');
  const intro = panel.locator('[formcontrolname="intro"]');
  const tagline = panel.locator('[formcontrolname="tagline"]');
  // Drafts persist across tabs, so switching never asks for confirmation.
  const switchTab = (target: ReturnType<typeof tab>) => target.click();

  await intro.fill('Mensagem da marcação em edição');
  await switchTab(home);
  await tagline.fill('Frase da página em edição');
  await switchTab(news);
  await panel.getByRole('button', { name: 'Nova novidade' }).click();
  await panel.getByRole('textbox', { name: 'Título' }).fill('Horário especial');

  await switchTab(team);
  const service = panel.getByRole('checkbox').first();
  await expect(service).toBeChecked();
  await service.uncheck();
  await panel.getByRole('button', { name: 'Guardar alterações' }).click();
  await expect.poll(() => writes.length).toBe(1);
  expect(writes[0]).toMatchObject({
    endpoint: 'settings',
    body: {
      intro: 'Mensagem da marcação em edição',
      serviceIds: ONLINE_BOOKING_SETTINGS_FIXTURE.serviceIds.slice(1),
    },
  });

  await switchTab(rules);
  await expect(intro).toHaveValue('Mensagem da marcação em edição');
  await switchTab(home);
  await expect(tagline).toHaveValue('Frase da página em edição');
  await panel.getByRole('button', { name: 'Guardar página pública' }).click();
  await expect(panel.getByText('Página pública guardada.')).toBeVisible();
  expect(writes[1]).toMatchObject({
    endpoint: 'profile',
    body: { tagline: 'Frase da página em edição' },
  });
  expect(writes[1]?.body).not.toHaveProperty('serviceIds');
  await switchTab(news);
  await expect(panel.getByRole('textbox', { name: 'Título' })).toHaveValue('Horário especial');
});

for (const viewport of VISUAL_VIEWPORTS) {
  test(`separadores acessíveis e sem transbordo a ${viewport.width}px`, async ({ page }) => {
    const api = await installMockApi(page, { role: 'leader' });
    await page.setViewportSize(viewport);
    await page.goto('/marcacao-online');
    for (const [key, label] of [
      ['marcacao', 'Regras e privacidade'],
      ['servicos-equipa', 'Serviços e equipa'],
      ['pagina-publica', 'Página pública'],
      ['novidades', 'Novidades'],
    ]) {
      const tab = page.getByRole('tab', { name: label });
      await tab.click();
      await expect(tab).toHaveAttribute('aria-selected', 'true');
      await expect(page.getByRole('tabpanel')).toHaveCount(1);
      await expectNoHorizontalOverflow(page, `${key}@${viewport.width}`);
      expect(await runAxeAudit(page)).toEqual([]);
      if (viewport.width !== 1024) {
        await page.screenshot({
          fullPage: true,
          path: `../.local/online-booking-after-${key}-${viewport.width}.png`,
        });
      }
    }
    api.assertClean();
  });
}

test('revela o separador Novidades dentro do scroller horizontal ao abrir diretamente a 390px', async ({
  page,
}) => {
  await installMockApi(page, { role: 'leader' });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/marcacao-online?tab=novidades');
  const news = page.getByRole('tab', { name: 'Novidades' });
  await expect(news).toHaveAttribute('aria-selected', 'true');
  await expect
    .poll(() =>
      news.evaluate((el) => {
        const scroller = el.closest('.overflow-x-auto');
        if (!scroller) return false;
        const scrollerRect = scroller.getBoundingClientRect();
        const tabRect = el.getBoundingClientRect();
        return tabRect.left >= scrollerRect.left - 1 && tabRect.right <= scrollerRect.right + 1;
      }),
    )
    .toBe(true);
});

test('recupera validação de endereço inválido a partir de Serviços e equipa', async ({ page }) => {
  await installMockApi(page, { role: 'leader' });
  await page.goto('/marcacao-online');
  const panel = page.getByRole('tabpanel');
  const rules = page.getByRole('tab', { name: 'Regras e privacidade' });
  const team = page.getByRole('tab', { name: 'Serviços e equipa' });
  const slug = panel.locator('[formcontrolname="slug"]');

  await slug.fill('');
  await team.click();
  await expect(team).toHaveAttribute('aria-selected', 'true');
  await expect(
    panel.getByText('Existem campos por corrigir em «Regras e privacidade» antes de guardar.'),
  ).toBeVisible();
  await panel.getByRole('button', { name: 'Rever regras e privacidade' }).click();

  await expect(rules).toHaveAttribute('aria-selected', 'true');
  await expect(slug).toHaveAttribute('aria-invalid', 'true');
  await expect(slug).toHaveAttribute('aria-describedby', 'slug-help slug-error');
  await expect(panel.locator('#slug-error')).toBeVisible();
  await expect(panel.locator('#slug-error')).toHaveText(
    'Indique um endereço para a página de marcação.',
  );

  await slug.fill('clinica-tejo');
  await expect(slug).not.toHaveAttribute('aria-invalid', 'true');
  await expect(slug).toHaveAttribute('aria-describedby', 'slug-help');
  await expect(panel.locator('#slug-error')).toHaveCount(0);
  await expect(panel.getByRole('button', { name: 'Guardar alterações' })).toBeEnabled();
});
