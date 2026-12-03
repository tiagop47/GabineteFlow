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
    await expect(summary).toContainText('Fisioterapia Motora');
    await expect(summary).toContainText('45 minutos');
    await expect(summary).toContainText(equipment.name);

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
  const book = page.getByRole('button', { name: 'Marcar', exact: true });
  await expect(book).toBeInViewport();
  expect((await book.boundingBox())?.height).toBeGreaterThanOrEqual(44);
  await book.click();
  await expect(page.getByRole('heading', { name: 'Os seus dados', exact: true })).toBeFocused();
  await expect(page.getByRole('complementary', { name: 'Resumo da marcação' })).toContainText(
    '14:00–14:45',
  );
  api.assertClean();
});
