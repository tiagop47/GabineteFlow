import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { writeFile } from 'node:fs/promises';

test('criar paciente, configurar serviço, marcar, reagendar e cancelar através da interface', async ({
  page,
}) => {
  const username = process.env['GF_E2E_USER'];
  const password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password)
    throw new Error('Configure GF_E2E_USER e GF_E2E_PASSWORD numa base de testes.');
  const consoleErrors: string[] = [];
  page.on('pageerror', (error) => consoleErrors.push(error.message));
  const suffix = Date.now().toString();
  await page.goto('/agenda');
  await expect(page).toHaveURL(/entrar/);
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page.getByRole('heading', { name: 'A sua agenda' })).toBeVisible();
  await page.getByRole('link', { name: 'Configuração', exact: true }).click();
  await page.getByRole('button', { name: 'Novo serviço', exact: true }).click();
  await page.getByLabel('Nome do serviço', { exact: true }).fill(`Sessão ${suffix}`);
  await page.getByLabel('Valor padrão (€)').fill('35');
  await page.getByRole('button', { name: 'Adicionar serviço' }).click();
  await expect(page.locator('.success[role="status"]')).toContainText('Serviço criado');
  await page.getByRole('button', { name: 'Novo profissional', exact: true }).click();
  await page.getByLabel('Nome', { exact: true }).fill(`Profissional ${suffix}`);
  await page.getByRole('button', { name: 'Adicionar profissional' }).click();
  await expect(page.locator('.success[role="status"]')).toContainText('Profissional criado');
  await page.getByRole('link', { name: 'Pacientes', exact: true }).click();
  await page.getByRole('button', { name: 'Novo paciente', exact: true }).click();
  await page.getByLabel('Nome', { exact: true }).fill(`Paciente ${suffix}`);
  await page.getByLabel('Telefone', { exact: true }).fill('910000000');
  await page
    .getByRole('dialog')
    .getByRole('button', { name: 'Criar paciente', exact: true })
    .click();
  await expect(page.getByRole('heading', { name: `Paciente ${suffix}` })).toBeVisible();
  await page.getByRole('button', { name: 'Marcar consulta' }).click();
  const dialog = page.getByRole('dialog');
  await dialog
    .getByRole('combobox', { name: 'Serviço', exact: true })
    .selectOption({ label: `Sessão ${suffix}` });
  await dialog
    .getByRole('combobox', { name: 'Profissional', exact: true })
    .selectOption({ label: `Profissional ${suffix}` });
  await dialog.getByLabel('Data e hora', { exact: true }).fill('2026-10-15T15:00');
  await expect(dialog.getByLabel('Valor previsto (€)')).toHaveValue('35');
  await dialog.getByRole('button', { name: 'Guardar marcação' }).click();
  await expect(dialog).not.toBeVisible();
  // Month may differ from the actual execution date; navigation through agenda date is deterministic.
  await page.getByRole('link', { name: 'Agenda', exact: true }).click();
  await page.getByLabel('Data da agenda').fill('2026-10-15');
  await page.getByLabel('Data da agenda').dispatchEvent('change');
  await expect(
    page.getByRole('button', { name: new RegExp(`Paciente ${suffix}.*Agendada`) }),
  ).toBeVisible();
  await page.screenshot({ path: 'test-results/agenda-desktop.png', fullPage: true });
  await page.getByRole('button', { name: new RegExp(`Paciente ${suffix}.*Agendada`) }).click();
  await expect(dialog.getByText('Detalhes da marcação')).toBeVisible();
  await dialog.getByRole('button', { name: 'Confirmar presença' }).click();
  await dialog.getByRole('button', { name: 'Sim, continuar' }).click();
  await expect(dialog.locator('gf-status')).toHaveText('Confirmada');
  await dialog.getByRole('button', { name: 'Reagendar', exact: true }).click();
  await dialog.getByLabel('Data e hora').fill('2026-10-15T16:00');
  await dialog.getByRole('button', { name: 'Guardar novo horário' }).click();
  await expect(dialog.getByText('16:00 – 16:45')).toBeVisible();
  await dialog.getByRole('button', { name: 'Cancelar marcação' }).click();
  await dialog.getByRole('button', { name: 'Sim, continuar' }).click();
  await expect(dialog.locator('gf-status')).toHaveText('Cancelada');
  await dialog.getByRole('button', { name: 'Fechar', exact: true }).click();
  await page.getByRole('button', { name: 'Semana', exact: true }).click();
  await expect(page.locator('.calendar.week')).toBeVisible();
  const accessibility = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21aa'])
    .analyze();
  await writeFile(
    'test-results/accessibility.json',
    JSON.stringify(accessibility.violations, null, 2),
  );
  expect(accessibility.violations.map((v) => ({ id: v.id, count: v.nodes.length }))).toEqual([]);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole('button', { name: 'Dia', exact: true }).click();
  await page.screenshot({ path: 'test-results/agenda-mobile.png', fullPage: true });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await expect(page.locator('.mobile-agenda')).toBeVisible();
  const mobileAccessibility = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21aa'])
    .analyze();
  expect(mobileAccessibility.violations.map((v) => ({ id: v.id, count: v.nodes.length }))).toEqual(
    [],
  );
  await page.reload();
  await expect(page.getByRole('heading', { name: 'A sua agenda' })).toBeVisible();
  await page.getByRole('button', { name: 'Terminar sessão', exact: true }).click();
  await expect(page).toHaveURL(/entrar/);
  expect(consoleErrors).toEqual([]);
});
