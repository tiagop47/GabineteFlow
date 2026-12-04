import { expect, test, type Page } from '@playwright/test';
import { mkdirSync } from 'node:fs';
import { installMockApi } from './mock-api';
import {
  APPOINTMENT_DETAILS_FIXTURE,
  APPOINTMENTS_FIXTURE,
  FIXED_DATE,
  TEAM_AGENDA_FIXTURE,
} from './fixtures';
import { auditResponsiveLayout, runAxeAudit, stabilizePage, VISUAL_VIEWPORTS } from './audit';
import type { AppointmentDetails } from '../../src/app/core/models';

test.use({ viewport: { width: 1024, height: 900 } });

async function expectToolbarRows(page: Page, maxRows: number) {
  const rows = await page.locator('.agenda-controls').evaluate((toolbar) => {
    const centers = Array.from(toolbar.querySelectorAll('button, select, input[type="search"]'))
      .filter((control) => control.getClientRects().length)
      .map((control) => {
        const box = control.getBoundingClientRect();
        return box.top + box.height / 2;
      })
      .sort((a, b) => a - b);
    // Buttons and fields can differ slightly in height within the same row.
    return centers.filter((center, index) => !index || center - centers[index - 1] > 22).length;
  });
  expect(rows).toBeLessThanOrEqual(maxRows);
}

test('Hoje abre o detalhe e permite corrigir chegada e confirmar cancelamento', async ({
  page,
}) => {
  const mock = await installMockApi(page, { role: 'reception' });
  let appointment = { ...APPOINTMENTS_FIXTURE[2] };
  await page.route(/\/api\/appointments\/apt-3(?:\?|$)/, async (route) => {
    await route.fulfill({ json: { ...APPOINTMENT_DETAILS_FIXTURE, payment: null, appointment } });
  });
  await page.route('**/api/appointments/apt-3/attendance', async (route) => {
    expect(route.request().headers()['if-match']).toBe(`"${appointment.version}"`);
    appointment = {
      ...appointment,
      attendance: route.request().postDataJSON().state,
      version: appointment.version + 1,
    };
    await route.fulfill({ json: appointment });
  });
  mkdirSync('../.local/captures', { recursive: true });
  await page.goto('/hoje');
  await expect(page.getByRole('heading', { name: 'A seguir', exact: true })).toBeVisible();
  await page.screenshot({ path: '../.local/captures/agx-hoje-1024.png', fullPage: true });
  const row = page.locator('ol button').filter({ hasText: appointment.patientName });
  await row.click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('button', { name: 'Iniciar atendimento' })).toBeVisible();
  expect(await dialog.locator('.action-grid button').count()).toBeLessThanOrEqual(3);
  await page.screenshot({ path: '../.local/captures/agx-detalhe-1024.png', fullPage: true });
  await dialog.getByRole('button', { name: 'Mais ações' }).click();
  await dialog.getByRole('button', { name: 'Anular chegada' }).click();
  await expect(dialog.getByRole('button', { name: 'Registar chegada' })).toBeVisible();
  await dialog.getByRole('button', { name: 'Mais ações' }).click();
  await page.keyboard.press('Escape');
  await expect(dialog.getByRole('button', { name: 'Mais ações' })).toBeFocused();
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Mais ações' }).click();
  await dialog.getByRole('button', { name: 'Cancelar marcação', exact: true }).click();
  await expect(
    dialog.getByText('O cancelamento não pode ser revertido.', { exact: false }),
  ).toBeVisible();
  await expect(dialog.getByText(appointment.patientName, { exact: false }).last()).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Confirmar cancelamento' })).toBeVisible();
  await page.screenshot({ path: '../.local/captures/agx-cancelar-1024.png', fullPage: true });
  await dialog.getByRole('button', { name: 'Voltar', exact: true }).click();
  await dialog.getByRole('button', { name: 'Fechar', exact: true }).click();
  await expect(row).toBeFocused();
  mock.assertClean();
});

test('Agenda mantém Nova marcação como ação principal dos pedidos online', async ({ page }) => {
  const mock = await installMockApi(page, { role: 'reception' });
  await page.goto('/agenda');
  await expect(page.locator('.resource-heading').first()).toBeVisible();
  const requests = page.getByRole('button', { name: 'Pedidos · 1' });
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await requests.click();
  const panel = page.getByRole('dialog', { name: 'Pedidos de marcação online' });
  const accept = panel.getByRole('button', { name: 'Aceitar', exact: true });
  await expect(accept).toBeVisible();
  await expect(accept).not.toHaveClass(/bg-brand-700/);
  await panel.getByRole('button', { name: 'Recusar', exact: true }).click();
  const refusal = page.getByRole('dialog', { name: 'Recusar pedido' });
  await expect(refusal).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(refusal).toHaveCount(0);
  await expect(panel.getByRole('button', { name: 'Recusar', exact: true })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(panel).toHaveCount(0);
  await expect(requests).toBeFocused();
  await page.screenshot({ path: '../.local/captures/agx-agenda-1024.png', fullPage: true });
  mock.assertClean();
});

test('A minha agenda apresenta apenas a coluna própria e omite Funcionário na lista', async ({
  page,
}) => {
  const mock = await installMockApi(page, { role: 'practitioner' });
  await page.goto('/agenda');
  await expect(page.getByRole('heading', { name: 'A minha agenda' })).toBeVisible();
  await expect(page.locator('.resource-heading')).toHaveCount(1);
  await expect(page.locator('.resource-heading')).toContainText('Rui');
  await page.getByRole('button', { name: 'Lista', exact: true }).click();
  await expect(page.getByRole('columnheader', { name: 'Funcionário' })).toHaveCount(0);
  await page.screenshot({ path: '../.local/captures/agx-minha-agenda-1024.png', fullPage: true });
  mock.assertClean();
});

test('Hoje abre diretamente as marcações por confirmar da data indicada', async ({ page }) => {
  const mock = await installMockApi(page, { role: 'reception' });
  await page.goto('/hoje');
  await page.getByRole('link', { name: /Confirmar na agenda/ }).click();
  await expect(page).toHaveURL(
    new RegExp(`/agenda\\?date=${FIXED_DATE}&view=list&status=unconfirmed$`),
  );
  const list = page.getByRole('region', { name: 'Lista de marcações' });
  await expect(
    list.getByRole('button', { name: APPOINTMENTS_FIXTURE[3].patientName }),
  ).toBeVisible();
  await expect(list.locator('tbody tr')).toHaveCount(1);
  await page.getByRole('button', { name: 'Ver todas' }).click();
  await expect(list.locator('tbody tr')).toHaveCount(4);
  mock.assertClean();
});

test('A lista móvel mostra seis marcações inteiras com acesso ao detalhe', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  const mock = await installMockApi(page, { role: 'reception' });
  const extra = ['15:00', '16:00'].map((time, index) => ({
    ...APPOINTMENTS_FIXTURE[3],
    id: 'apt-density-' + index,
    patientName: 'Cliente de teste ' + (index + 1),
    startsAt: FIXED_DATE + 'T' + time + ':00Z',
    endsAt: FIXED_DATE + 'T' + time.slice(0, 3) + '45:00Z',
  }));
  await page.route(/\/api\/agenda\/team\?/, (route) =>
    route.fulfill({
      json: { ...TEAM_AGENDA_FIXTURE, appointments: [...APPOINTMENTS_FIXTURE, ...extra] },
    }),
  );
  // The shared detail mock always answers with the first (completed) appointment; this row needs its own.
  const arrived = APPOINTMENTS_FIXTURE[2];
  const arrivedDetails: AppointmentDetails = {
    appointment: arrived,
    contact: { phone: arrived.patientPhone ?? null, email: null },
    payment: null,
    xd: { status: 'NotLinked', customer: null, lastVerifiedAt: null },
  };
  await page.route(new RegExp(`/api/appointments/${arrived.id}(\\?|$)`), (route) =>
    route.fulfill({ json: arrivedDetails }),
  );
  await page.goto('/agenda');
  const list = page.getByRole('region', { name: 'Lista de marcações' });
  const rows = list.getByRole('listitem').getByRole('button');
  await expect(rows).toHaveCount(6);
  expect(
    await rows.evaluateAll((items) =>
      items.every((item) => {
        const row = item.getBoundingClientRect();
        return row.height >= 44 && row.bottom <= window.innerHeight;
      }),
    ),
  ).toBe(true);
  await page.screenshot({ path: '../.local/captures/agenda-lista-seis-390-actual.png' });
  await rows.filter({ hasText: arrived.patientName }).click();
  const detail = page.getByRole('dialog', { name: 'Detalhes da marcação' });
  await expect(detail.getByRole('link', { name: arrived.patientName })).toBeVisible();
  await expect(detail.getByRole('button', { name: 'Iniciar atendimento' })).toBeVisible();
  mock.assertClean();
});

for (const viewport of [
  { width: 320, height: 640 },
  { width: 360, height: 740 },
  { width: 390, height: 844 },
]) {
  test(`Barra móvel mostra o pedido pendente e mantém os alvos a ${viewport.width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize(viewport);
    const mock = await installMockApi(page, { role: 'reception' });
    await page.goto('/agenda');
    await expect(
      page.getByRole('region', { name: 'Lista de marcações' }).getByRole('listitem'),
    ).toHaveCount(APPOINTMENTS_FIXTURE.length);
    const title = page.getByRole('heading', { name: 'Agenda', exact: true });
    const more = page.getByRole('button', {
      name: 'Mais opções, 1 pedido online por responder',
      exact: true,
    });
    await expect(more.locator('gf-badge')).toHaveText('1');
    await expect(more).toHaveAttribute('aria-expanded', 'false');
    await expect(title).toBeInViewport({ ratio: 1 });
    await stabilizePage(page);
    const titleBox = (await title.boundingBox())!;
    for (const control of [
      page.getByRole('button', { name: 'Nova marcação', exact: true }),
      page.getByRole('button', { name: 'Pesquisar na agenda', exact: true }),
      more,
    ]) {
      await expect(control).toBeInViewport({ ratio: 1 });
      const box = (await control.boundingBox())!;
      expect(box.width).toBeGreaterThanOrEqual(44);
      expect(box.height).toBeGreaterThanOrEqual(44);
      expect(titleBox.y + titleBox.height / 2).toBeGreaterThanOrEqual(box.y);
      expect(titleBox.y + titleBox.height / 2).toBeLessThanOrEqual(box.y + box.height);
    }
    expect(await auditResponsiveLayout(page)).toEqual([]);
    expect(await runAxeAudit(page)).toEqual([]);
    await page.screenshot({ path: testInfo.outputPath(`after2-${viewport.width}.png`) });
    if (viewport.width === 320) await expect(page).toHaveScreenshot('agenda-pedidos-320.png');
    mock.assertClean();
  });
}

test('Pesquisa e opções da agenda móvel abrem com foco e deixam a lista em primeiro plano', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 });
  const mock = await installMockApi(page, { role: 'reception' });
  await page.goto('/agenda');
  const search = page.getByRole('button', { name: 'Pesquisar na agenda' });
  const field = page.getByRole('searchbox', { name: 'Procurar cliente na agenda' });
  const more = page.getByRole('button', { name: /^Mais(?: opções,|$)/ });
  const professional = page.getByRole('combobox', { name: 'Profissional' });
  await expect(field).toBeHidden();
  await expect(professional).toBeHidden();
  await expect(page.getByRole('button', { name: 'Nova marcação' })).toBeVisible();
  await search.click();
  await expect(field).toBeFocused();
  await field.fill(APPOINTMENTS_FIXTURE[0].patientName);
  const rows = page.getByRole('region', { name: 'Lista de marcações' }).getByRole('listitem');
  await expect(rows).toHaveCount(1);
  await page.keyboard.press('Escape');
  await expect(search).toBeFocused();
  await expect(field).toBeHidden();
  await expect(rows).toHaveCount(1);
  await search.click();
  await expect(field).toHaveValue(APPOINTMENTS_FIXTURE[0].patientName);
  await field.clear();
  await expect(rows).toHaveCount(APPOINTMENTS_FIXTURE.length);

  await more.click();
  await expect(page.getByRole('group', { name: 'Mais opções da agenda' })).toBeFocused();
  await expect(professional).toBeVisible();
  await expect(field).toBeHidden();
  expect(await auditResponsiveLayout(page)).toEqual([]);
  expect(await runAxeAudit(page)).toEqual([]);
  await professional.focus();
  await page.keyboard.press('Escape');
  await expect(professional).toBeHidden();
  await expect(more).toBeFocused();

  await page.setViewportSize({ width: 320, height: 640 });
  expect(await auditResponsiveLayout(page)).toEqual([]);
  await page.setViewportSize({ width: 640, height: 844 });
  await expect(more).toBeVisible();
  await expect(field).toBeHidden();
  await page.setViewportSize({ width: 641, height: 844 });
  await expect(more).toBeHidden();
  await expect(field).toBeVisible();
  mock.assertClean();
});

test('Sem seletor nativo, o campo de data abre por baixo sem tapar o período seguinte', async ({
  page,
}) => {
  const mock = await installMockApi(page, { role: 'reception' });
  await page.addInitScript(() => {
    Reflect.deleteProperty(HTMLInputElement.prototype, 'showPicker');
  });
  await page.goto('/agenda');
  const trigger = page.getByRole('button', { name: /^Escolher data/ });
  await trigger.click();
  const field = page.getByLabel('Data da agenda');
  await expect(field).toBeFocused();
  const [fieldBox, triggerBox, nextBox] = await Promise.all([
    field.boundingBox(),
    trigger.boundingBox(),
    page.getByRole('button', { name: 'Período seguinte' }).boundingBox(),
  ]);
  expect(fieldBox!.y).toBeGreaterThanOrEqual(triggerBox!.y + triggerBox!.height);
  const overlaps =
    fieldBox!.x < nextBox!.x + nextBox!.width &&
    nextBox!.x < fieldBox!.x + fieldBox!.width &&
    fieldBox!.y < nextBox!.y + nextBox!.height &&
    nextBox!.y < fieldBox!.y + fieldBox!.height;
  expect(overlaps).toBe(false);
  await field.fill('2026-10-16');
  await expect(trigger).toContainText('16/10');
  mock.assertClean();
});

for (const viewport of VISUAL_VIEWPORTS) {
  test(`Agenda ocupa o espaço do shell e abre na hora útil a ${viewport.width}px`, async ({
    page,
  }) => {
    await page.setViewportSize(viewport);
    const mock = await installMockApi(page, { role: 'reception' });
    await page.goto('/agenda');
    if (viewport.width === 390) {
      const more = page.getByRole('button', { name: /^Mais(?: opções,|$)/ });
      await more.click();
      await expect(page.getByRole('button', { name: 'Lista', exact: true })).toHaveAttribute(
        'aria-pressed',
        'true',
      );
      await expect(page.getByText('Na receção · Chegou')).toBeVisible();
      await page.getByRole('button', { name: 'Grelha', exact: true }).click();
      const headings = page.locator('.resource-heading');
      await expect(headings).toHaveCount(1);
      await expect(headings).toContainText('Ana');
      await more.click();
      await page
        .getByRole('group', { name: 'Profissional na grelha' })
        .getByRole('button', { name: 'Dr. Rui Tavares' })
        .click();
      await expect(headings).toHaveCount(1);
      await expect(headings).toContainText('Rui');
    }

    const grid = page.locator('.resource-scroll');
    await expect(grid).toBeVisible();
    const geometry = await grid.evaluate((element) => ({
      scrollTop: element.scrollTop,
      bottom: element.getBoundingClientRect().bottom,
      pageHeight: document.documentElement.scrollHeight,
      viewportHeight: window.innerHeight,
      minSlotHeight: Math.min(
        ...Array.from(
          element.querySelectorAll('button.slot-button'),
          (button) => button.getBoundingClientRect().height,
        ),
      ),
    }));
    expect(geometry.scrollTop).toBe(44 * 44);
    expect(geometry.minSlotHeight).toBeGreaterThanOrEqual(44);
    expect(geometry.bottom).toBeCloseTo(geometry.viewportHeight, 0);
    expect(geometry.pageHeight).toBe(geometry.viewportHeight);
    expect.soft(await auditResponsiveLayout(page)).toEqual([]);
    expect.soft(await runAxeAudit(page)).toEqual([]);

    if (viewport.width > 390) {
      const maxRows = viewport.width === 1440 ? 1 : 2;
      await expectToolbarRows(page, maxRows);
      await page.getByRole('button', { name: 'Semana', exact: true }).click();
      const week = page.getByRole('region', { name: 'Agenda semanal' });
      await expect(week).toBeVisible();
      await expectToolbarRows(page, maxRows);
      await week.getByRole('button', { name: 'Ver 24 h (00:00–24:00)' }).click();
      const weekGeometry = await week.evaluate((element) => ({
        scrolled: element.scrollTop,
        overflow: element.scrollWidth - element.clientWidth,
        minDayWidth: Math.min(
          ...Array.from(
            element.querySelectorAll('.week-cell'),
            (cell) => cell.getBoundingClientRect().width,
          ),
        ),
      }));
      expect(weekGeometry.scrolled).toBeGreaterThan(0);
      expect(weekGeometry.minDayWidth).toBeGreaterThanOrEqual(120);
      if (viewport.width === 1024) {
        expect(weekGeometry.overflow).toBeGreaterThan(0);
        const hour = week.locator('[data-week-hour="11"]');
        const left = await hour.evaluate((item) => item.getBoundingClientRect().left);
        await week.evaluate((element) => (element.scrollLeft = element.scrollWidth));
        expect(await hour.evaluate((item) => item.getBoundingClientRect().left)).toBe(left);
      } else {
        expect(weekGeometry.overflow).toBe(0);
      }
      await expect(week.getByText('domingo, 18/10', { exact: true })).toBeInViewport();
      expect(
        await week.locator('.appointment').evaluateAll((cards) =>
          cards.every((card) => {
            const title = card.querySelector('.card-title')!;
            const status = card.querySelector('gf-status')!;
            return (
              getComputedStyle(title).textOverflow === 'ellipsis' &&
              status.getBoundingClientRect().right <= card.getBoundingClientRect().right
            );
          }),
        ),
      ).toBe(true);
      expect.soft(await auditResponsiveLayout(page)).toEqual([]);
      expect.soft(await runAxeAudit(page)).toEqual([]);
    } else {
      await page.getByRole('button', { name: /^Mais(?: opções,|$)/ }).click();
      const requests = page.getByRole('button', { name: 'Pedidos · 1' });
      await requests.click();
      const dialog = page.getByRole('dialog', { name: 'Pedidos de marcação online' });
      await expect(dialog).toBeVisible();
      expect.soft(await auditResponsiveLayout(page)).toEqual([]);
      expect.soft(await runAxeAudit(page)).toEqual([]);
      await page.keyboard.press('Escape');
      await expect(dialog).toBeHidden();
      await expect(requests).toBeFocused();
    }
    mock.assertClean();
  });
}
