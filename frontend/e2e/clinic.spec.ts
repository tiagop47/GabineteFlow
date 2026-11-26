import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { writeFile } from 'node:fs/promises';

test('criar cliente, configurar serviço, marcar, reagendar e cancelar através da interface', async ({
  page,
}, testInfo) => {
  const username = process.env['GF_E2E_USER'];
  const password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password)
    throw new Error('Configure GF_E2E_USER e GF_E2E_PASSWORD numa base de testes.');
  const consoleErrors: string[] = [];
  page.on('pageerror', (error) => consoleErrors.push(error.message));
  const suffix = Date.now().toString();
  await page.goto('/agenda');
  await expect(page).toHaveURL(/entrar/);
  await page.goto('/entrar');
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Palavra-passe', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page).toHaveURL(/\/hoje$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
  expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);
  await expect(
    page
      .getByRole('navigation', { name: 'Navegação principal' })
      .getByRole('link', { name: 'Hoje', exact: true }),
  ).toBeVisible();
  await page.getByRole('link', { name: 'Abrir agenda', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Agenda de marcações' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Hoje', exact: true })).toBeVisible();
  await page.getByRole('link', { name: 'Configuração', exact: true }).click();
  await page.getByRole('button', { name: 'Novo serviço', exact: true }).click();
  await page.getByLabel('Nome do serviço', { exact: true }).fill(`Sessão ${suffix}`);
  await page.getByLabel('Valor padrão (€)').fill('35');
  await page.getByRole('button', { name: 'Adicionar serviço' }).click();
  await expect(page.locator('gf-alert[tone="success"]').getByRole('status')).toContainText(
    'Serviço criado',
  );
  await page.getByRole('tab', { name: 'Funcionários', exact: true }).click();
  await page.getByRole('link', { name: 'Criar e gerir funcionários', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Funcionários' })).toBeVisible();
  const newEmployeePanel = page
    .locator('section.panel')
    .filter({ has: page.getByRole('heading', { name: 'Novo funcionário' }) });
  await newEmployeePanel.getByLabel('Nome', { exact: true }).fill(`Profissional ${suffix}`);
  await newEmployeePanel
    .getByLabel('Nome de acesso', { exact: true })
    .fill(`profissional.${suffix}`);
  await newEmployeePanel.getByLabel(/Palavra-passe inicial/).fill(`Gf!${suffix}987A`);
  await newEmployeePanel.getByRole('button', { name: 'Criar funcionário', exact: true }).click();
  await expect(page.locator('gf-alert[tone="success"]').getByRole('status')).toContainText(
    'Conta de funcionário criada',
  );
  await page.getByRole('link', { name: 'Clientes', exact: true }).click();
  await page.getByRole('button', { name: 'Novo cliente', exact: true }).click();
  await page.getByLabel('Nome', { exact: true }).fill(`Cliente ${suffix}`);
  await page.getByLabel('Telefone / Telemóvel', { exact: true }).fill('+351910000000');
  await page
    .getByRole('dialog')
    .getByRole('button', { name: 'Criar cliente', exact: true })
    .click();
  await expect(page.getByRole('heading', { name: `Cliente ${suffix}` })).toBeVisible();
  await page.getByRole('button', { name: 'Marcar', exact: true }).click();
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
    page.getByRole('button', { name: new RegExp(`Cliente ${suffix}.*Agendada`) }),
  ).toBeVisible();
  // A second resource and client are test fixtures; book through the real resource-column UI.
  const csrf = (await (await page.request.get('/api/auth/csrf')).json()).token;
  const headers = { 'X-CSRF-TOKEN': csrf };
  const me = await (await page.request.get('/api/auth/me')).json();
  const professionalResponse = await page.request.post('/api/team/members', {
    headers,
    data: {
      name: `Colega ${suffix}`,
      username: `colega.${suffix}`,
      password: `Gf!${suffix}654A`,
      establishmentId: me.clinicId,
      transferBufferMinutes: 0,
    },
  });
  expect(professionalResponse.status()).toBe(201);
  const practitionersList = await (await page.request.get('/api/practitioners')).json();
  const practitionersItems: { id: string; name: string }[] =
    practitionersList.items ?? practitionersList;
  const colleague = practitionersItems.find((item) => item.name === `Colega ${suffix}`)!;
  expect(colleague).toBeDefined();
  const patientResponse = await page.request.post('/api/patients', {
    headers,
    data: { name: `Cliente paralelo ${suffix}`, phone: '919876543' },
  });
  expect(patientResponse.status()).toBe(201);
  await page.reload();
  await page.getByLabel('Data da agenda').fill('2026-10-15');
  await page.getByLabel('Data da agenda').dispatchEvent('change');
  await page
    .getByRole('button', { name: `Marcar com Colega ${suffix} às 15:00`, exact: true })
    .click();
  await expect(dialog.getByRole('combobox', { name: 'Profissional', exact: true })).toHaveValue(
    colleague.id,
  );
  await dialog.getByLabel('Cliente', { exact: true }).fill(`Cliente paralelo ${suffix}`);
  await dialog.getByRole('button', { name: new RegExp(`Cliente paralelo ${suffix}`) }).click();
  await dialog
    .getByRole('combobox', { name: 'Serviço', exact: true })
    .selectOption({ label: `Sessão ${suffix}` });
  await dialog.getByRole('button', { name: 'Guardar marcação' }).click();
  await expect(dialog).not.toBeVisible();
  const firstBlock = page.locator('.resource-appointment').filter({ hasText: `Cliente ${suffix}` });
  const secondBlock = page
    .locator('.resource-appointment')
    .filter({ hasText: `Cliente paralelo ${suffix}` });
  await expect(firstBlock).toHaveCount(1);
  await expect(secondBlock).toHaveCount(1);
  expect(await firstBlock.evaluate((element) => (element as HTMLElement).style.gridRow)).toBe(
    await secondBlock.evaluate((element) => (element as HTMLElement).style.gridRow),
  );
  expect(
    await firstBlock.evaluate((element) => (element as HTMLElement).style.gridColumn),
  ).not.toBe(await secondBlock.evaluate((element) => (element as HTMLElement).style.gridColumn));
  const clientSearch = page.getByRole('searchbox', { name: 'Procurar cliente na agenda' });
  await clientSearch.fill('919 876 543');
  await expect(secondBlock).toHaveClass(/search-match/);
  await expect(page.getByRole('region', { name: 'Resumo de receção' })).toContainText(
    `Colega ${suffix}`,
  );
  await clientSearch.fill('');
  await page
    .getByRole('button', { name: 'Marcar com ' + `Profissional ${suffix} às 23:45`, exact: true })
    .click();
  await expect(dialog.getByLabel('Data e hora', { exact: true })).toHaveValue('2026-10-15T23:45');
  await dialog.getByRole('button', { name: 'Fechar', exact: true }).click();
  await page.locator('.resource-scroll').evaluate((element) => {
    element.scrollTop = 15 * 4 * 44;
  });
  await page.evaluate(() => window.scrollTo(0, 0));
  await page.screenshot({ path: testInfo.outputPath('agenda-desktop.png'), fullPage: true });
  await page.getByRole('button', { name: new RegExp(`Cliente ${suffix}.*Agendada`) }).click();
  await expect(dialog.getByText('Detalhes da marcação')).toBeVisible();
  await expect(dialog.locator('a[href="tel:+351910000000"]')).toBeVisible();
  await expect(
    dialog.getByRole('link', { name: 'Abrir conversa com o cliente no WhatsApp' }),
  ).toHaveAttribute('href', 'https://wa.me/351910000000');
  await dialog.getByRole('button', { name: 'Registar chegada', exact: true }).click();
  await expect(
    dialog.getByRole('button', { name: 'Iniciar atendimento', exact: true }),
  ).toBeVisible();
  await dialog.getByRole('button', { name: 'Registar pagamento', exact: true }).click();
  await dialog.getByRole('button', { name: /Confirmar e emitir talão/ }).click();
  const receipt = page.getByRole('dialog', { name: 'Talão de Recebimento', exact: true });
  await expect(receipt).toBeVisible();
  await receipt
    .locator('.ticket-actions')
    .getByRole('button', { name: 'Fechar', exact: true })
    .click();
  await expect(receipt).not.toBeVisible();
  await expect(dialog.getByText(/Pagamento registado ·/)).toBeVisible();
  await expect(dialog.getByRole('button', { name: /Registar pagamento/ })).toHaveCount(0);
  await dialog.getByRole('button', { name: 'Reimprimir talão', exact: true }).click();
  await expect(receipt).toBeVisible();
  await receipt
    .locator('.ticket-actions')
    .getByRole('button', { name: 'Fechar', exact: true })
    .click();
  await expect(receipt).not.toBeVisible();
  await dialog.getByRole('button', { name: 'Fechar', exact: true }).click();
  await page.getByRole('button', { name: new RegExp(`Cliente ${suffix}.*Agendada`) }).click();
  await expect(dialog.getByText(/Pagamento registado ·/)).toBeVisible();
  await expect(dialog.getByRole('button', { name: /Registar pagamento/ })).toHaveCount(0);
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
  // Dense weekly cells and unbroken names must stay within their own day column.
  const longPatientResponse = await page.request.post('/api/patients', {
    headers,
    data: {
      name: 'ClienteComNomeMuitoLongoParaVerificarQueNaoSaiDaColunaDaAgendaSemanal',
    },
  });
  expect(longPatientResponse.status()).toBe(201);
  const longServiceResponse = await page.request.post('/api/services', {
    headers,
    data: {
      name: 'Tratamento prolongado para verificar a descrição dentro do cartão semanal',
      durationMinutes: 30,
      price: 35,
    },
  });
  expect(longServiceResponse.status()).toBe(201);
  const weeklyBookingResponse = await page.request.post('/api/appointments', {
    headers: { ...headers, 'Idempotency-Key': crypto.randomUUID() },
    data: {
      patientId: (await longPatientResponse.json()).id,
      serviceId: (await longServiceResponse.json()).id,
      practitionerId: colleague.id,
      startsAt: '2026-10-15T16:00:00+01:00',
    },
  });
  expect(weeklyBookingResponse.status()).toBe(201);
  await page.reload();
  await page.getByLabel('Data da agenda').fill('2026-10-15');
  await page.getByLabel('Data da agenda').dispatchEvent('change');
  await page.getByRole('button', { name: 'Semana', exact: true }).click();
  await expect(page.locator('.calendar.week')).toBeVisible();
  const weeklyLongCard = page
    .locator('.calendar.week .appointment')
    .filter({ hasText: 'ClienteComNomeMuitoLongo' });
  await weeklyLongCard.scrollIntoViewIfNeeded();
  async function expectWeeklyCardsContained() {
    expect(
      await page.locator('.calendar.week .appointment').evaluateAll((cards) =>
        cards.every((card) => {
          const bounds = card.getBoundingClientRect();
          const cell = card.parentElement!.getBoundingClientRect();
          if (
            getComputedStyle(card).flexDirection !== 'column' ||
            bounds.left < cell.left - 1 ||
            bounds.right > cell.right + 1
          )
            return false;
          return [...card.querySelectorAll('strong, small, span')].every((child) => {
            const range = document.createRange();
            range.selectNodeContents(child);
            return [...range.getClientRects()].every(
              (rect) => rect.left >= bounds.left - 1 && rect.right <= bounds.right + 1,
            );
          });
        }),
      ),
    ).toBe(true);
  }
  await expectWeeklyCardsContained();
  await page.screenshot({ path: testInfo.outputPath('agenda-week-desktop.png'), fullPage: true });
  const accessibility = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21aa'])
    .analyze();
  await writeFile(
    testInfo.outputPath('accessibility.json'),
    JSON.stringify(accessibility.violations, null, 2),
  );
  expect(accessibility.violations.map((v) => ({ id: v.id, count: v.nodes.length }))).toEqual([]);
  await page.setViewportSize({ width: 390, height: 844 });
  await expectWeeklyCardsContained();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await page.screenshot({ path: testInfo.outputPath('agenda-week-mobile.png'), fullPage: true });
  await page.getByRole('button', { name: 'Dia', exact: true }).click();
  await page.screenshot({ path: testInfo.outputPath('agenda-mobile.png'), fullPage: true });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  await expect(page.locator('.resource-scroll')).toBeVisible();
  await expect(page.locator('.resource-heading')).toHaveCount(2);
  const mobileAccessibility = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21aa'])
    .analyze();
  expect(mobileAccessibility.violations.map((v) => ({ id: v.id, count: v.nodes.length }))).toEqual(
    [],
  );
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/meu-gabinete');
  await expect(page.getByRole('heading', { name: 'O meu gabinete', exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: /Abrir agenda/ })).toBeVisible();
  await expect(
    page.getByRole('heading', { name: 'Gerir o gabinete e a equipa', exact: true }),
  ).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath('personal-desktop.png'), fullPage: true });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.evaluate(async () => {
    await Promise.all(
      document
        .getAnimations()
        .filter((animation) =>
          Number.isFinite(Number(animation.effect?.getComputedTiming().endTime)),
        )
        .map((animation) => animation.finished.catch(() => {})),
    );
  });
  await page.screenshot({ path: testInfo.outputPath('personal-mobile.png'), fullPage: true });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
  const personalAccessibility = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21aa'])
    .analyze();
  expect(
    personalAccessibility.violations.map((violation) => ({
      id: violation.id,
      count: violation.nodes.length,
    })),
  ).toEqual([]);
  await page.goto('/agenda');
  await page.reload();
  await expect(page.getByRole('region', { name: 'Agenda de marcações' })).toBeVisible();
  // Mobile: account actions live in the navigation drawer.
  await page.getByRole('button', { name: 'Abrir menu' }).click();
  await page.getByRole('button', { name: 'Terminar sessão', exact: true }).click();
  await expect(page).toHaveURL(/entrar/);
  expect(consoleErrors).toEqual([]);
});
