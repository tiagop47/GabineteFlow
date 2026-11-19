import { test, expect, APIRequestContext } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { readFile } from 'node:fs/promises';

test('cliente anónimo escolhe serviço e profissional, revê e guarda pedido real pendente', async ({
  page,
  playwright,
}, testInfo) => {
  const staff = await playwright.request.newContext({
    baseURL: process.env['GF_E2E_URL'] ?? 'https://localhost:7247',
    ignoreHTTPSErrors: true,
  });
  async function write(
    client: APIRequestContext,
    method: 'POST' | 'PUT',
    url: string,
    data: unknown,
  ) {
    const csrf = await (await client.get('/api/auth/csrf')).json();
    const response = await client.fetch(url, {
      method,
      data,
      headers: { 'X-CSRF-TOKEN': csrf.token },
    });
    expect(response.ok(), `${url}: ${await response.text()}`).toBe(true);
    return response;
  }
  try {
    await write(staff, 'POST', '/api/auth/login', {
      username: process.env['GF_E2E_USER'],
      password: process.env['GF_E2E_PASSWORD'],
    });
    const marker = Date.now().toString();
    const service = await (
      await write(staff, 'POST', '/api/services', {
        name: `Avaliação online ${marker}`,
        durationMinutes: 30,
        price: 35,
      })
    ).json();
    const me = await (await staff.get('/api/auth/me')).json();
    const people: { id: string; name: string }[] = [];
    for (const [index, name] of ['Ana Online', 'Rui Online'].entries()) {
      const fullName = `${name} ${marker}`;
      let person: { id: string; name: string };
      if (me.organizationRole === 'Leader') {
        await write(staff, 'POST', '/api/team/members', {
          name: fullName,
          username: `online.${index}.${marker}`,
          password: `Gf!${marker}${index}aZ9`,
          establishmentId: me.clinicId,
          transferBufferMinutes: 0,
        });
        const listed = await (await staff.get('/api/practitioners')).json();
        const items: { id: string; name: string }[] = listed.items ?? listed;
        person = items.find((item) => item.name === fullName)!;
      } else {
        person = await (
          await write(staff, 'POST', '/api/practitioners', { name: fullName })
        ).json();
      }
      people.push(person);
      await write(staff, 'PUT', `/api/practitioners/${person.id}/availability`, {
        enforced: true,
        windows: Array.from({ length: 7 }, (_, dayOfWeek) => ({
          dayOfWeek,
          startMinute: 540,
          endMinute: 720,
        })),
        closedDates: [],
        version: 0,
      });
    }
    const current = await staff.get('/api/online-booking/settings');
    const version = current.status() === 204 ? 0 : (await current.json()).version;
    const slug = `online-${marker}`;
    await write(staff, 'PUT', '/api/online-booking/settings', {
      enabled: true,
      slug,
      minNoticeHours: 0,
      maxDaysAhead: 30,
      serviceIds: [service.id],
      intro: 'Cuidados perto de si. Escolha a sua próxima consulta.',
      version,
    });
    const errors: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));
    // Reproduce a published legacy page whose team has no online availability.
    const allPeople = await (await staff.get('/api/practitioners')).json();
    for (const person of allPeople.filter((person: { active: boolean }) => person.active)) {
      const hours = await (await staff.get(`/api/practitioners/${person.id}/availability`)).json();
      await write(staff, 'PUT', `/api/practitioners/${person.id}/availability`, {
        enforced: true,
        windows: [],
        closedDates: [],
        version: hours.version,
      });
    }
    await page.goto(`/marcar/${slug}`);
    await expect(
      page.getByText('Marcações online temporariamente indisponíveis', { exact: true }),
    ).toBeVisible();
    await expect(page.locator('input[type="date"]')).toHaveCount(0);
    // A leader can repair the setup in the module itself, without guessing dates in the public page.
    await page.context().addCookies((await staff.storageState()).cookies);
    await page.goto('/marcacao-online');
    await expect(
      page.getByText(/A página não tem profissionais disponíveis para marcação online/),
    ).toBeVisible();
    await expect(
      page.getByRole('button', { name: 'Guardar alterações', exact: true }),
    ).toBeDisabled();
    await page
      .getByRole('button', { name: `${people[1].name} · Configurar disponibilidade`, exact: true })
      .click();
    await page
      .getByRole('button', { name: 'Preencher dias úteis, 09–13 e 14–18', exact: true })
      .click();
    await page.getByRole('button', { name: 'Guardar horário', exact: true }).click();
    await expect(page.getByText('Horário guardado.', { exact: true })).toBeVisible();
    await expect(
      page.getByRole('button', { name: 'Guardar alterações', exact: true }),
    ).toBeEnabled();
    await page.getByRole('button', { name: 'Fechar horário', exact: true }).click();
    await page.screenshot({
      path: testInfo.outputPath('online-booking-setup.png'),
      fullPage: true,
    });
    await page.context().clearCookies();
    await page.goto(`/marcar/${slug}`);
    await expect(page.getByRole('heading', { name: 'Serviço', exact: true })).toBeVisible();
    await page.getByRole('button', { name: new RegExp(service.name) }).click();
    const tomorrow = await page.evaluate(() => {
      const now = new Date();
      now.setDate(now.getDate() + 1);
      while (now.getDay() === 0 || now.getDay() === 6) now.setDate(now.getDate() + 1);
      return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    });
    await page.getByLabel('Escolher dia', { exact: true }).fill(tomorrow);
    await page.getByLabel('Com quem prefere marcar?').selectOption(people[1].id);
    await expect(page.getByRole('button', { name: /09:00–09:30/ }).first()).toBeVisible();
    await page.screenshot({
      path: testInfo.outputPath('online-booking-desktop.png'),
      fullPage: true,
    });
    expect(
      (await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa']).analyze())
        .violations,
    ).toEqual([]);
    await page.setViewportSize({ width: 390, height: 844 });
    await page.screenshot({
      path: testInfo.outputPath('online-booking-mobile.png'),
      fullPage: true,
    });
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
    await page
      .getByRole('button', { name: /09:00–09:30/ })
      .first()
      .click();
    await page.getByLabel('Nome completo', { exact: true }).fill('Cliente E2E Online');
    await page.getByLabel('Telemóvel', { exact: true }).fill('912 789 456');
    await page.getByRole('checkbox').check();
    await page.getByRole('button', { name: 'Rever o meu pedido', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Rever pedido', exact: true })).toBeVisible();
    await expect(page.getByText('+351912789456', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Enviar pedido de marcação', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'O seu pedido foi recebido' })).toBeVisible();
    await expect(page.getByText('Aguarda confirmação', { exact: true })).toBeVisible();
    const downloadPromise = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Guardar comprovativo do pedido' }).click();
    const download = await downloadPromise;
    const receipt = await readFile((await download.path())!, 'utf8');
    expect(receipt).toContain('aguarda confirmação');
    expect(receipt).toContain(people[1].name);
    expect(receipt).toContain('não confirma a consulta');
    const pending = await (await staff.get('/api/online-booking/requests')).json();
    expect(
      pending.filter((item: { patientName: string }) => item.patientName === 'Cliente E2E Online'),
    ).toHaveLength(1);
    expect(
      (await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa']).analyze())
        .violations,
    ).toEqual([]);
    await page.screenshot({
      path: testInfo.outputPath('online-booking-receipt.png'),
      fullPage: true,
    });
    expect(errors).toEqual([]);
  } finally {
    await staff.dispose();
  }
});
