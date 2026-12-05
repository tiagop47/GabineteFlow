import { expect, test, type Page } from '@playwright/test';
import { APPOINTMENTS_FIXTURE, LEADER_USER } from './fixtures';
import { installMockApi } from './mock-api';

const recoveryTitle = 'Ocorreu um erro inesperado neste ecrã.';
const longName = 'Gabinete de Atendimento Integrado São João da Freguesia de Santa Maria';
const choices = [
  { id: LEADER_USER.clinicId, name: longName },
  ...Array.from({ length: 24 }, (_, index) => ({
    id: `clinic-${index}`,
    name: `${longName} ${index + 1}`,
  })),
];

async function globalFailure(page: Page) {
  await page.evaluate(() => {
    void Promise.reject(new Error('Falha sintética alheia ao ecrã'));
  });
}

test('shell final · a falha global sobrepõe-se à ficha sem destruir o rascunho', async ({
  page,
}, testInfo) => {
  const api = await installMockApi(page);
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto('/pacientes');
  await page.getByRole('button', { name: 'Novo cliente' }).click();
  const draft = page.locator('gf-patient-editor input[formcontrolname="name"]');
  await draft.fill('Rascunho fictício');
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'Continuar a editar' }).click();
  const original = await draft.elementHandle();

  await globalFailure(page);

  const recovery = page.getByRole('dialog', { name: recoveryTitle });
  await expect(page.getByText(recoveryTitle, { exact: true })).toBeVisible();
  await expect(draft).toHaveValue('Rascunho fictício');
  expect(await original?.evaluate((input) => input.isConnected)).toBe(true);
  expect(await original?.evaluate((input) => input.closest('[inert]') !== null)).toBe(true);
  await expect(recovery.getByRole('button', { name: 'Recarregar página' })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(recovery).toBeVisible();
  await testInfo.attach('recuperação a 1440 px', {
    body: await page.screenshot(),
    contentType: 'image/png',
  });
  api.assertClean();
});

test('shell final · recuperação em /conta recarrega a página', async ({ page }) => {
  const api = await installMockApi(page);
  await page.goto('/conta');
  await expect(page.getByRole('heading', { name: 'Alterar palavra-passe' })).toBeVisible();
  await globalFailure(page);
  await page.getByRole('button', { name: 'Recarregar página' }).click();
  await expect(page.getByRole('heading', { name: 'Alterar palavra-passe' })).toBeVisible();
  await expect(page.getByRole('dialog', { name: recoveryTitle })).toHaveCount(0);
  await globalFailure(page);
  await page.getByRole('link', { name: 'Voltar ao início' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
  api.assertClean();
});

test('shell final · recuperação antes de o shell montar', async ({ page }) => {
  const api = await installMockApi(page);
  let release!: () => void;
  const waiting = new Promise<void>((resolve) => (release = resolve));
  await page.route('**/api/auth/me', async (route) => {
    await waiting;
    await route.fulfill({ json: LEADER_USER });
  });
  const validating = page.waitForRequest('**/api/auth/me');
  await page.goto('/hoje');
  await validating;
  try {
    await expect(page.locator('gf-shell')).toHaveCount(0);
    await globalFailure(page);
    await expect(page.getByRole('button', { name: 'Recarregar página' })).toBeVisible();
  } finally {
    release();
  }
  await expect(page.locator('gf-shell')).toBeAttached();
  await expect(page.getByRole('dialog', { name: recoveryTitle })).toBeVisible();
  api.assertClean();
});

test('shell final · uma falha a carregar o módulo do shell oferece recuperação', async ({
  page,
}) => {
  const api = await installMockApi(page);
  const failedChunks: string[] = [];
  await page.route('**/chunk-*.js', async (route) => {
    const response = await route.fetch();
    if ((await response.text()).includes('selector: "gf-shell"')) {
      failedChunks.push(route.request().url());
      await route.abort('failed');
    } else {
      await route.fulfill({ response });
    }
  });
  await page.goto('/hoje');
  await expect(page.getByRole('button', { name: 'Recarregar página' })).toBeVisible();
  expect(failedChunks).toHaveLength(1);
  await expect(page.locator('gf-shell')).toHaveCount(0);
  api.assertClean();
});

test.describe('shell final · toque', () => {
  test.use({ hasTouch: true, viewport: { width: 390, height: 600 } });

  for (const width of [360, 390, 430]) {
    test(`seletor rolado a ${width}px mostra nomes completos, mantém a rota e expõe a recusa`, async ({
      page,
    }, testInfo) => {
      await page.setViewportSize({ width, height: 600 });
      const api = await installMockApi(page);
      await page.route('**/api/auth/establishments', (route) => route.fulfill({ json: choices }));
      let release!: () => void;
      const waiting = new Promise<void>((resolve) => (release = resolve));
      await page.route('**/api/auth/me', async (route) => {
        if (route.request().headers()['x-establishment-id'] === 'clinic-0') {
          await waiting;
          await route.fulfill({ status: 403, json: { code: 'EstablishmentAccessDenied' } });
        } else {
          await route.fulfill({ json: { ...LEADER_USER, clinicName: longName } });
        }
      });
      await page.goto('/hoje');
      const heading = page.getByRole('heading', { level: 1, name: 'Hoje' });
      await expect(heading).toBeVisible();
      const original = await heading.elementHandle();
      await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
      await expect.poll(() => page.evaluate(() => scrollY)).toBeGreaterThan(0);

      await page.locator('.establishment-switcher-btn').tap();
      const panel = page.locator('#establishment-panel');
      await expect(panel).toBeInViewport();
      const box = (await panel.boundingBox())!;
      expect(box.x).toBeGreaterThanOrEqual(16);
      expect(box.x + box.width).toBeLessThanOrEqual(width - 16);
      expect(box.y + box.height).toBeLessThanOrEqual(600);
      const name = panel.locator('.dropdown-item-name').first();
      expect(await name.evaluate((element) => getComputedStyle(element).whiteSpace)).toBe('normal');
      expect(await name.evaluate((element) => element.scrollWidth)).toBeLessThanOrEqual(
        await name.evaluate((element) => element.clientWidth),
      );
      const list = panel.locator('.dropdown-list');
      expect(
        await list.evaluate((element) => element.scrollHeight - element.clientHeight),
      ).toBeGreaterThan(0);

      const request = page.waitForRequest(
        (req) =>
          req.url().endsWith('/api/auth/me') && req.headers()['x-establishment-id'] === 'clinic-0',
      );
      await panel.getByRole('button', { name: `${longName} 1`, exact: true }).tap();
      await request;
      try {
        expect(await original?.evaluate((element) => element.isConnected)).toBe(true);
        await expect(panel.getByText('A mudar…')).toBeVisible();
      } finally {
        release();
      }
      const error = panel.getByRole('alert');
      await expect(error).toContainText('Já não tem acesso');
      await expect(error).toBeInViewport();
      expect(await original?.evaluate((element) => element.isConnected)).toBe(true);
      if (width === 390) {
        await testInfo.attach('seletor a 390 px', {
          body: await page.screenshot(),
          contentType: 'image/png',
        });
      }
      await page.keyboard.press('Escape');
      await expect(panel).toHaveCount(0);
      await expect(page.locator('.topbar').getByRole('alert')).toHaveCount(0);
      api.assertClean();
    });
  }

  test('a gaveta mostra a falha da sessão junto ao botão', async ({ page }) => {
    const api = await installMockApi(page);
    await page.route('**/api/auth/logout', (route) => route.abort('failed'));
    await page.goto('/hoje');
    await page.getByRole('button', { name: 'Abrir menu' }).tap();
    const drawer = page.getByRole('dialog', { name: 'Navegação principal' });
    await drawer.getByRole('button', { name: 'Terminar sessão' }).tap();
    const alert = drawer.getByRole('alert');
    await expect(alert).toContainText('Não foi possível contactar o gabinete');
    await expect(alert).toBeInViewport();
    await expect(drawer.getByRole('button', { name: 'Terminar sessão' })).toBeEnabled();
    api.assertClean();
  });

  test('a gaveta mostra quando o navegador impede bloquear o ecrã', async ({ page }) => {
    const api = await installMockApi(page);
    await page.addInitScript(() => {
      const setItem = Storage.prototype.setItem;
      Storage.prototype.setItem = function (key, value) {
        if (key === 'gabineteflow.screen-lock') throw new Error('Armazenamento indisponível');
        setItem.call(this, key, value);
      };
    });
    await page.goto('/hoje');
    await page.getByRole('button', { name: 'Abrir menu' }).tap();
    const drawer = page.getByRole('dialog', { name: 'Navegação principal' });
    await drawer.getByRole('button', { name: 'Bloquear ecrã' }).tap();
    await expect(drawer.getByRole('alert')).toHaveText(
      'Não foi possível concluir a ação. Tente novamente.',
    );
    api.assertClean();
  });

  test('Tab e Escape ficam com a reautenticação quando a gaveta está aberta', async ({ page }) => {
    const api = await installMockApi(page);
    let release!: () => void;
    const waiting = new Promise<void>((resolve) => (release = resolve));
    await page.route('**/api/today', async (route) => {
      await waiting;
      await route.fulfill({ status: 401, json: { code: 'Unauthorized' } });
    });
    await page.goto('/hoje');
    await page.getByRole('button', { name: 'Abrir menu' }).tap();
    release();

    const reauth = page.getByRole('dialog', { name: 'A sessão terminou' });
    await expect(reauth.getByLabel('Palavra-passe')).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(reauth.getByRole('button', { name: 'Retomar sessão' })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(reauth).toBeVisible();
    await expect(page.locator('#main-navigation')).toHaveClass(/\bopen\b/);
    api.assertClean();
  });

  test('gestos entre o fundo e o diálogo não o fecham, um toque direto fecha-o', async ({
    page,
  }) => {
    const api = await installMockApi(page);
    await page.goto('/pacientes');
    await page.getByRole('button', { name: 'Novo cliente' }).tap();
    const dialog = page.getByRole('dialog', { name: 'Novo cliente' });
    const box = (await dialog.boundingBox())!;
    const inside = { x: box.x + box.width / 2, y: box.y + 15 };
    const outside = { x: 2, y: 2 };
    for (const [start, end] of [
      [outside, inside],
      [inside, outside],
    ]) {
      await page.mouse.move(start.x, start.y);
      await page.mouse.down();
      await page.mouse.move(end.x, end.y, { steps: 4 });
      await page.mouse.up();
      await expect(dialog).toBeVisible();
    }
    await page.touchscreen.tap(outside.x, outside.y);
    await expect(dialog).toHaveCount(0);
    api.assertClean();
  });

  test('um pagamento incerto continua protegido depois de Voltar', async ({ page }) => {
    const api = await installMockApi(page);
    const appointment = { ...APPOINTMENTS_FIXTURE[0], paymentRecorded: false };
    await page.route(/\/api\/appointments\/apt-1\?/, (route) =>
      route.fulfill({ json: { appointment, xd: { status: 'NotConfigured' } } }),
    );
    await page.route('**/api/session-packs/patients/*', (route) => route.fulfill({ json: [] }));
    const keys: string[] = [];
    await page.route('**/api/cash-register/movements', (route) => {
      keys.push(route.request().headers()['idempotency-key']);
      return route.abort('failed');
    });
    await page.goto('/agenda');
    // Phones open the list by default; this journey checks the grid card.
    await page.getByRole('button', { name: /^Mais(?: opções,|$)/ }).tap();
    await page.getByRole('button', { name: 'Grelha', exact: true }).tap();
    await page.locator('.resource-appointment').filter({ hasText: appointment.patientName }).tap();
    const detail = page.getByRole('dialog', { name: 'Detalhes da marcação' });
    await detail.getByRole('button', { name: 'Registar pagamento e emitir talão' }).tap();
    await detail.getByLabel('Notas').fill('Nota fictícia');
    await detail.getByRole('link', { name: appointment.patientName }).tap();
    const confirmation = page.getByRole('dialog', { name: 'Descartar alterações?' });
    await confirmation.getByRole('button', { name: 'Continuar a editar' }).tap();
    await expect(confirmation).toHaveCount(0);
    await expect(detail.getByLabel('Notas')).toHaveValue('Nota fictícia');
    await detail.getByRole('button', { name: 'Confirmar e emitir talão' }).tap();
    await expect(
      detail.getByText('O resultado do pagamento ficou por confirmar.', { exact: false }),
    ).toBeVisible();
    await detail.getByRole('button', { name: 'Voltar', exact: true }).tap();
    await page.touchscreen.tap(2, 2);
    await expect(
      confirmation.getByText('proteção contra duplicação', { exact: false }),
    ).toBeVisible();
    await confirmation.getByRole('button', { name: 'Continuar a editar' }).tap();
    await expect(confirmation).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(confirmation).toBeVisible();
    expect(keys).toHaveLength(1);
    expect(keys[0]).toBeTruthy();
    api.assertClean();
  });

  const draftDialogs = [
    {
      path: '/caixa',
      open: 'Registar movimento',
      editor: 'Registar movimento de caixa',
      field: 'input[formcontrolname="notes"]',
      discard: 'Descartar movimento?',
    },
    {
      path: '/artigos',
      open: 'Novo artigo',
      editor: 'Novo artigo',
      field: 'input[formcontrolname="name"]',
      discard: 'Descartar artigo?',
    },
    {
      path: '/vendas/historico',
      open: 'Anular',
      editor: 'Anular venda',
      field: 'input[name="reason"]',
      discard: 'Descartar motivo?',
    },
  ];

  for (const { path, open, editor, field, discard } of draftDialogs) {
    test(`${editor} protege um rascunho por Escape e toque no fundo`, async ({ page }) => {
      const api = await installMockApi(page);
      if (path === '/artigos') {
        await page.route('**/api/session-packs/templates', (route) =>
          route.request().method() === 'GET' ? route.fulfill({ json: [] }) : route.fallback(),
        );
      }
      await page.goto(path);
      await page.getByRole('button', { name: open, exact: true }).first().tap();
      const dialog = page.getByRole('dialog', { name: editor, exact: true });
      const input = dialog.locator(field);
      await input.fill('Rascunho fictício');
      const confirmation = page.getByRole('dialog', { name: discard });
      await page.keyboard.press('Escape');
      await confirmation.getByRole('button', { name: 'Continuar a editar' }).tap();
      await expect(confirmation).toHaveCount(0);
      await expect(input).toHaveValue('Rascunho fictício');
      await page.touchscreen.tap(2, 2);
      await confirmation.getByRole('button', { name: 'Descartar e fechar' }).tap();
      await expect(dialog).toHaveCount(0);
      api.assertClean();
    });
  }
});
