import { test, expect } from '@playwright/test';

test('receção preenche cancelamento após confirmar com o paciente, mantendo histórico', async ({
  page,
}) => {
  const username = process.env['GF_E2E_USER'],
    password = process.env['GF_E2E_PASSWORD'];
  if (!username || !password)
    throw new Error('Configure credenciais da base de teste descartável.');
  await page.goto('/entrar');
  await page.getByLabel('Utilizador', { exact: true }).fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page.getByRole('heading', { name: 'Agenda', exact: true })).toBeVisible();
  const token = (await (await page.request.get('/api/auth/csrf')).json()).token;
  const headers = { 'X-CSRF-TOKEN': token };
  const suffix = Date.now().toString();
  async function create(path: string, data: object) {
    const response = await page.request.post('/api/' + path, { headers, data });
    expect(response.status()).toBe(201);
    return response.json();
  }
  const patient = await create('patients', { name: 'Espera ' + suffix, phone: '+351910000000' });
  const service = await create('services', {
    name: 'Sessão espera ' + suffix,
    durationMinutes: 45,
    price: 35,
  });
  const person = await create('practitioners', { name: 'Profissional espera ' + suffix });
  const next = new Date();
  next.setUTCDate(next.getUTCDate() + 2);
  next.setUTCHours(12, 0, 0, 0);
  const booked = await page.request.post('/api/appointments', {
    headers: { ...headers, 'Idempotency-Key': crypto.randomUUID() },
    data: {
      patientId: patient.id,
      serviceId: service.id,
      practitionerId: person.id,
      startsAt: next.toISOString(),
    },
  });
  expect(booked.status()).toBe(201);
  const vacancy = await booked.json();
  expect(
    (
      await page.request.post(`/api/appointments/${vacancy.id}/cancel`, {
        headers: { ...headers, 'If-Match': '"1"' },
      })
    ).status(),
  ).toBe(200);
  await page.getByRole('link', { name: 'Agenda Inteligente', exact: true }).click();
  await expect(
    page.getByRole('heading', { name: 'Agenda Inteligente', exact: true }),
  ).toBeVisible();
  await page.getByLabel('Pesquisar paciente', { exact: true }).fill('Espera ' + suffix);
  await expect(page.getByLabel('Paciente', { exact: true }).locator('option')).toHaveCount(2);
  await page.getByLabel('Paciente', { exact: true }).selectOption(patient.id);
  await page.getByLabel('Serviço', { exact: true }).selectOption(service.id);
  const day = next.toISOString().slice(0, 10);
  await page.getByLabel('Disponível a partir de', { exact: true }).fill(day + 'T08:00');
  await page.getByLabel('Disponível até', { exact: true }).fill(day + 'T20:00');
  await page.getByRole('button', { name: 'Adicionar à lista', exact: true }).click();
  await expect(
    page.getByText('Paciente adicionado à lista de espera. Nenhuma mensagem enviada.'),
  ).toBeVisible();
  await page
    .getByRole('button', { name: new RegExp('Sessão espera ' + suffix + '.*Profissional espera') })
    .click();
  await page.getByRole('button', { name: 'Escolher Espera ' + suffix, exact: true }).click();
  const before = await page.request.get('/api/smart-scheduling/waitlist');
  expect(
    (await before.json()).items.find((item: { patientId: string }) => item.patientId === patient.id)
      .status,
  ).toBe('Waiting');
  await page
    .getByRole('button', { name: 'Confirmado com o paciente · criar marcação', exact: true })
    .click();
  await expect(
    page.getByText('Marcação criada. A vaga foi ocupada e a entrada ficou tratada.'),
  ).toBeVisible();
  await expect(page.getByRole('cell', { name: 'Marcada', exact: true })).toBeVisible();
  await page.reload();
  await expect(page.getByRole('cell', { name: 'Marcada', exact: true })).toBeVisible();
  await page.screenshot({ path: 'test-results/agenda-inteligente.png', fullPage: true });
  await page.setViewportSize({ width: 390, height: 844 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});
