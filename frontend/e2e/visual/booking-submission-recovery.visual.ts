import { expect, test } from '@playwright/test';
import { expectNoHorizontalOverflow, runAxeAudit } from './audit';
import { PUBLIC_SLOTS_FIXTURE } from './fixtures';
import { installMockApi } from './mock-api';

for (const width of [390, 1440]) {
  test(`recupera o pedido de marcação com resposta incerta a ${width} px`, async ({
    page,
  }, testInfo) => {
    const api = await installMockApi(page, { role: 'anonymous', portalSession: true });
    const requests: { key: string | null; body: string | null }[] = [];
    await page.route('**/api/patient-portal/session/clinica-tejo/requests', async (route) => {
      const request = route.request();
      if (request.method() !== 'POST') return route.fallback();
      requests.push({
        key: await request.headerValue('Idempotency-Key'),
        body: request.postData(),
      });
      if (requests.length === 1) return route.fulfill({ status: 504, json: {} });
      await route.fulfill({
        status: 201,
        json: {
          ...PUBLIC_SLOTS_FIXTURE[0],
          reference: 'GFSINTETICO',
          serviceName: 'Fisioterapia Motora',
        },
      });
    });

    await page.setViewportSize({ width, height: 900 });
    await page.goto('/marcar/clinica-tejo');
    await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
    await page.getByRole('button', { name: /14:00/ }).first().click();
    await page.screenshot({
      path: testInfo.outputPath('horario-escolhido.png'),
      animations: 'disabled',
    });
    await page.getByRole('button', { name: 'Continuar', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Rever pedido' })).toBeVisible();
    await expectNoHorizontalOverflow(page, `revisão a ${width} px`);
    expect(await runAxeAudit(page)).toEqual([]);
    await page.screenshot({
      path: testInfo.outputPath('revisao.png'),
      animations: 'disabled',
      fullPage: true,
    });
    await page.getByRole('checkbox', { name: /Autorizo/ }).check();
    await page.getByRole('button', { name: 'Enviar pedido de marcação' }).click();

    await expect(page.getByRole('heading', { name: 'Falta verificar o pedido' })).toBeFocused();
    await expect(page.getByRole('link', { name: 'Ver os meus pedidos' })).toHaveAttribute(
      'href',
      '/marcar/clinica-tejo/conta',
    );
    await expectNoHorizontalOverflow(page, `recuperação a ${width} px`);
    expect(await runAxeAudit(page)).toEqual([]);
    await page.screenshot({
      path: testInfo.outputPath('pedido-incerto.png'),
      animations: 'disabled',
    });

    await page.getByRole('button', { name: 'Tentar o mesmo pedido' }).click();
    await expect(page.getByRole('heading', { name: 'O seu pedido foi recebido' })).toBeFocused();
    await expect(page.getByRole('link', { name: 'Ver os meus pedidos' })).toBeVisible();
    await expect(page.getByText('Referência do pedido', { exact: true })).toBeVisible();
    await expectNoHorizontalOverflow(page, `comprovativo a ${width} px`);
    expect(await runAxeAudit(page)).toEqual([]);
    await page.screenshot({
      path: testInfo.outputPath('comprovativo.png'),
      animations: 'disabled',
      fullPage: true,
    });
    expect(requests[0].key).toBeTruthy();
    expect(requests).toEqual([requests[0], requests[0]]);
    api.assertClean();
  });
}

test('mantém a recuperação após recarregar e voltar dos pedidos', async ({ page }) => {
  const api = await installMockApi(page, { role: 'anonymous', portalSession: true });
  let submissions = 0;
  await page.route('**/api/patient-portal/session/clinica-tejo/requests', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback();
    submissions++;
    expect(await page.evaluate(() => JSON.stringify(sessionStorage))).not.toContain(
      'Mariana Silva',
    );
    expect(await page.evaluate(() => JSON.stringify(sessionStorage))).not.toContain(
      'mariana@exemplo.pt',
    );
    expect(await page.evaluate(() => JSON.stringify(sessionStorage))).not.toContain('912345678');
    await route.fulfill({ status: 504, json: {} });
  });
  await page.setViewportSize({ width: 390, height: 900 });
  await page.goto('/marcar/clinica-tejo');
  await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
  await page.getByRole('button', { name: /14:00/ }).first().click();
  await page.getByRole('button', { name: 'Continuar', exact: true }).click();
  await page.getByRole('checkbox', { name: /Autorizo/ }).check();
  await page.getByRole('button', { name: 'Enviar pedido de marcação' }).click();

  const recovery = page.getByRole('heading', { name: 'Falta verificar o pedido' });
  await expect(recovery).toBeFocused();
  await page.reload();
  await expect(recovery).toBeFocused();
  await expect(page.getByRole('button', { name: 'Tentar o mesmo pedido' })).toHaveCount(0);
  await page.getByRole('link', { name: 'Ver os meus pedidos' }).click();
  await expect(page).toHaveURL(/\/conta$/);
  await page.goBack();
  await expect(recovery).toBeFocused();
  await expect(page.getByRole('button', { name: 'Enviar pedido de marcação' })).toHaveCount(0);
  expect(submissions).toBe(1);

  await page.getByRole('button', { name: 'Iniciar um pedido novo' }).click();
  await expect(page.getByRole('heading', { name: 'Serviço', exact: true })).toBeFocused();
  api.assertClean();
});
