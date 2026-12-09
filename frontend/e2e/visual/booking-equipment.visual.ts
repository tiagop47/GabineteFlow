import { expect, test } from '@playwright/test';
import { expectNoHorizontalOverflow, runAxeAudit, stabilizePage, VISUAL_VIEWPORTS } from './audit';
import { PUBLIC_BOOKING_PAGE_FIXTURE, PUBLIC_HOME_FIXTURE, PUBLIC_SLOTS_FIXTURE } from './fixtures';
import { installMockApi } from './mock-api';

const bookingApi = '/api/public/booking/clinica-tejo';
const [equipment] = PUBLIC_HOME_FIXTURE.equipment;
const equipmentServiceId = 'srv-reab';
const ordinaryServiceId = 'srv-aval';

for (const viewport of VISUAL_VIEWPORTS) {
  test(`marcar-publico-maquinas (${viewport.width})`, async ({ page }) => {
    const api = await installMockApi(page, { role: 'anonymous' });
    const bookingWrites: string[] = [];
    page.on('request', (request) => {
      const { pathname } = new URL(request.url());
      if (
        (pathname === bookingApi || pathname.startsWith(`${bookingApi}/`)) &&
        !['GET', 'HEAD', 'OPTIONS'].includes(request.method())
      ) {
        bookingWrites.push(`${request.method()} ${pathname}`);
      }
    });
    const slotReads: {
      method: string;
      serviceId: string | null;
      date: string | null;
      practitionerId: string | null;
    }[] = [];

    await page.route(`**${bookingApi}`, (route) =>
      route.request().method() === 'GET'
        ? route.fulfill({
            json: {
              ...PUBLIC_BOOKING_PAGE_FIXTURE,
              equipment: [equipment],
              services: PUBLIC_BOOKING_PAGE_FIXTURE.services.map((service) =>
                service.id === equipmentServiceId
                  ? { ...service, equipmentId: equipment.id }
                  : service,
              ),
            },
          })
        : route.fallback(),
    );
    await page.route(`**${bookingApi}/slots?*`, async (route) => {
      const request = route.request();
      const url = new URL(request.url());
      slotReads.push({
        method: request.method(),
        serviceId: url.searchParams.get('serviceId'),
        date: url.searchParams.get('date'),
        practitionerId: url.searchParams.get('practitionerId'),
      });
      await route.fulfill({
        json:
          url.searchParams.get('serviceId') === equipmentServiceId
            ? PUBLIC_SLOTS_FIXTURE.map((slot) => ({ ...slot, equipmentId: equipment.id }))
            : [],
      });
    });

    await page.setViewportSize(viewport);
    await page.goto('/marcar/clinica-tejo');

    const ordinaryService = page.getByRole('button', { name: /Avaliação Funcional Inicial/ });
    await expect(ordinaryService).toBeVisible();
    expect(slotReads).toEqual([]);

    await ordinaryService.click();
    await expect(page.getByText('Sem horários livres neste dia')).toBeVisible();
    const equipmentName = page.getByRole('heading', { name: equipment.name });
    await expect(equipmentName).toHaveCount(0);

    const steps = page.getByRole('navigation', { name: 'Etapas da marcação' });
    await steps.getByRole('button', { name: 'Serviço', exact: true }).click();
    await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();

    // Each slot appears once in the period grid; the duplicated availability
    // cards are gone, and the machine is named in the summary aside.
    await expect(page.getByRole('region', { name: 'Disponibilidade da equipa' })).toHaveCount(0);
    await expect(
      page.getByRole('region', { name: 'Disponibilidade dos equipamentos' }),
    ).toHaveCount(0);
    const slotButton = page.getByRole('button', { name: /14:00–14:45/ });
    await expect(slotButton).toHaveCount(1);
    await expect(slotButton).toContainText('Dra. Ana Marques');
    const summary = page.getByRole('complementary', { name: 'Resumo da marcação' });
    const serviceSummary =
      viewport.width < 1024 ? page.getByRole('group', { name: 'Serviço selecionado' }) : summary;
    await expect(serviceSummary).toContainText('Fisioterapia Motora');
    await expect(serviceSummary).toContainText('45 minutos');
    await expect(serviceSummary).toContainText(equipment.name);

    for (const name of ['Outra data', 'Atualizar horários']) {
      const button = page.getByRole('button', { name, exact: true });
      await expect(button).toBeVisible();
      const { width, height, inset } = await button.evaluate((element) => {
        const label = document.createRange();
        label.selectNodeContents(element);
        const target = element.getBoundingClientRect();
        return {
          width: target.width,
          height: target.height,
          inset: label.getBoundingClientRect().left - target.left,
        };
      });
      expect(width, name).toBeGreaterThanOrEqual(44);
      expect(height, name).toBeGreaterThanOrEqual(44);
      expect(inset, name).toBeCloseTo(0);
    }

    await expectNoHorizontalOverflow(page, `marcar-publico-maquinas@${viewport.width}`);
    await stabilizePage(page);
    expect(await runAxeAudit(page)).toEqual([]);
    await expect(page).toHaveScreenshot(`marcar-publico-maquinas-${viewport.width}.png`, {
      fullPage: true,
    });

    await slotButton.focus();
    await page.keyboard.press('Enter');
    await expect(slotButton).toBeFocused();
    await expect(slotButton).toHaveAttribute('aria-pressed', 'true');
    const continueButton = page.getByRole('button', { name: 'Continuar', exact: true });
    await expect(continueButton).toBeInViewport();
    await expect(continueButton.locator('..')).toContainText('14:00–14:45');
    await page.keyboard.press('Tab');
    await expect(page.getByRole('button', { name: 'Ir para Continuar' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(continueButton).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { name: 'Os seus dados', exact: true })).toBeFocused();
    await expect(summary).toContainText('14:00–14:45');
    await expect(summary).toContainText('Dra. Ana Marques');
    await expect(page.getByRole('button', { name: 'Enviar pedido de marcação' })).toHaveCount(0);
    expect(slotReads).toEqual([
      { method: 'GET', serviceId: ordinaryServiceId, date: '2026-10-15', practitionerId: null },
      { method: 'GET', serviceId: equipmentServiceId, date: '2026-10-15', practitionerId: null },
    ]);
    expect(bookingWrites).toEqual([]);
    api.assertClean();
  });
}

test('marcar-publico: catálogo abre no telemóvel e a barra escolhe a primeira vaga', async ({
  page,
}) => {
  const api = await installMockApi(page, { role: 'anonymous' });
  const extraService = { id: 'srv-extra', name: 'Serviço adicional', durationMinutes: 30 };
  await page.route(`**${bookingApi}`, (route) =>
    route.fulfill({
      json: {
        ...PUBLIC_BOOKING_PAGE_FIXTURE,
        services: [...PUBLIC_BOOKING_PAGE_FIXTURE.services, extraService],
      },
    }),
  );
  await page.setViewportSize(VISUAL_VIEWPORTS[0]);
  await page.goto('/marcar/clinica-tejo');

  const extra = page.getByRole('button', { name: /Serviço adicional/ });
  const expand = page.getByRole('button', { name: 'Ver todos' });
  await expect(extra).toBeHidden();
  await expect(expand).toHaveAttribute('aria-expanded', 'false');
  await expand.click();
  await expect(extra).toBeVisible();
  const collapse = page.getByRole('button', { name: 'Ver menos' });
  await expect(collapse).toHaveAttribute('aria-expanded', 'true');
  await collapse.click();
  await expect(extra).toBeHidden();

  await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
  await page.getByRole('button', { name: 'Outra data', exact: true }).click();
  expect((await page.getByLabel('Escolher dia').boundingBox())?.width).toBeGreaterThan(200);
  const book = page.getByRole('button', { name: 'Escolher', exact: true });
  await expect(book).toBeInViewport();
  expect((await book.boundingBox())?.height).toBeGreaterThanOrEqual(44);
  await book.click();
  await expect(page.getByRole('heading', { name: 'Horário', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Continuar', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Os seus dados', exact: true })).toBeFocused();
  await expect(page.getByRole('complementary', { name: 'Resumo da marcação' })).toContainText(
    '14:00–14:45',
  );
  api.assertClean();
});

test.describe('horários em ecrã tátil', () => {
  test.use({ hasTouch: true, viewport: { width: 390, height: 844 } });

  test('uma atualização substituída pela mudança de dia não altera a pesquisa atual', async ({
    page,
  }) => {
    const api = await installMockApi(page, { role: 'anonymous' });
    let firstDayReads = 0;
    let releaseRefresh!: () => void;
    let refreshStarted!: () => void;
    const refreshBarrier = new Promise<void>((resolve) => {
      releaseRefresh = resolve;
    });
    const observedRefresh = new Promise<void>((resolve) => {
      refreshStarted = resolve;
    });
    await page.route(`**${bookingApi}/slots?*`, async (route) => {
      const date = new URL(route.request().url()).searchParams.get('date');
      if (date === '2026-10-15') {
        if (++firstDayReads > 1) {
          refreshStarted();
          await refreshBarrier;
        }
        await route.fulfill({ json: PUBLIC_SLOTS_FIXTURE }).catch(() => undefined);
        return;
      }
      await route.fulfill({
        json: PUBLIC_SLOTS_FIXTURE.map((slot) => ({
          ...slot,
          startsAt: slot.startsAt.replace('2026-10-15', '2026-10-16'),
          endsAt: slot.endsAt.replace('2026-10-15', '2026-10-16'),
        })),
      });
    });

    await page.goto('/marcar/clinica-tejo');
    await page.getByRole('button', { name: /Fisioterapia Motora/ }).tap();
    await page
      .getByRole('button', { name: /14:00–14:45/ })
      .first()
      .tap();
    await page.getByRole('button', { name: 'Atualizar horários' }).tap();
    await observedRefresh;
    try {
      const days = page.getByRole('group', { name: 'Dias disponíveis para pesquisa' });
      await days.getByRole('button').nth(1).tap();
      await expect(page.getByRole('heading', { name: /16 de outubro/ })).toBeVisible();
    } finally {
      releaseRefresh();
    }
    await expect(
      page.getByText('O horário que tinha escolhido já não está disponível.'),
    ).toHaveCount(0);
    await expect(page.getByText(/horário anterior deixou de estar selecionado/)).toBeVisible();
    await expect(page.getByRole('button', { name: /14:00–14:45/ }).first()).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    await page
      .getByRole('group', { name: 'Dias disponíveis para pesquisa' })
      .getByRole('button')
      .first()
      .tap();
    await expect(page.getByRole('button', { name: /14:00–14:45/ }).first()).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    api.assertClean();
  });

  test('remover a seleção ao mudar de dia, recuperar um erro e distinguir um dia sem vagas', async ({
    page,
  }) => {
    const api = await installMockApi(page, { role: 'anonymous' });
    let failed = false;
    await page.route(`**${bookingApi}/slots?*`, (route) => {
      const date = new URL(route.request().url()).searchParams.get('date');
      if (date === '2026-10-15') return route.fulfill({ json: PUBLIC_SLOTS_FIXTURE });
      if (failed) return route.fulfill({ json: [] });
      failed = true;
      return route.fulfill({ status: 503, json: {} });
    });

    await page.goto('/marcar/clinica-tejo');
    await page.getByRole('button', { name: /Avaliação Funcional Inicial/ }).tap();
    const slot = page.getByRole('button', { name: /14:00–14:45/ }).first();
    await slot.tap();
    await expect(slot).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('button', { name: 'Continuar', exact: true })).toBeInViewport();

    const days = page.getByRole('group', { name: 'Dias disponíveis para pesquisa' });
    await days.getByRole('button').nth(1).tap();
    await expect(
      page.getByText('o horário anterior deixou de estar selecionado', { exact: false }),
    ).toBeVisible();
    await expect(page.getByRole('button', { name: 'Continuar', exact: true })).toHaveCount(0);
    await expect(page.getByText('Sem horários livres neste dia')).toHaveCount(0);
    await page.getByRole('button', { name: 'Tentar carregar horários novamente' }).tap();
    await expect(page.getByText('Sem horários livres neste dia')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Escolher', exact: true })).toHaveCount(0);
    api.assertClean();
  });
});
