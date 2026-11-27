import { expect, test } from '@playwright/test';
import { mkdirSync } from 'node:fs';
import { installMockApi } from './mock-api';
import { APPOINTMENT_DETAILS_FIXTURE, APPOINTMENTS_FIXTURE } from './fixtures';

test.use({ viewport: { width: 1024, height: 900 } });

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
  const accept = page.getByRole('button', { name: 'Aceitar', exact: true }).first();
  await expect(accept).toBeVisible();
  await expect(accept).not.toHaveClass(/bg-brand-700/);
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
  await page.getByRole('button', { name: /Lista do dia/ }).click();
  await expect(page.getByRole('columnheader', { name: 'Funcionário' })).toHaveCount(0);
  await page.screenshot({ path: '../.local/captures/agx-minha-agenda-1024.png', fullPage: true });
  mock.assertClean();
});
