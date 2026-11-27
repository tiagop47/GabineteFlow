import { expect, test } from '@playwright/test';
import { expectNoHorizontalOverflow, runAxeAudit, stabilizePage, VISUAL_VIEWPORTS } from './audit';
import { LEADER_USER } from './fixtures';
import { installMockApi } from './mock-api';

test('shell lateral sem scroll vertical com todos os módulos (390, 1024, 1366, 1440)', async ({
  page,
}) => {
  const api = await installMockApi(page, { role: 'leader' });
  // Registered last so this overrides the shared /api/auth/me stub: the shell reference must show
  // the heaviest case, with every module (and therefore every group child) visible.
  await page.route('**/api/auth/me', (route) =>
    route.fulfill({
      json: {
        ...LEADER_USER,
        activeModules: [...LEADER_USER.activeModules, 'SmartScheduling'],
      },
    }),
  );

  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto('/hoje');
  await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Gestão' })).toBeVisible();
  await stabilizePage(page);

  const auditReport: Record<string, Awaited<ReturnType<typeof runAxeAudit>>> = {};

  for (const viewport of [VISUAL_VIEWPORTS[0], VISUAL_VIEWPORTS[1], VISUAL_VIEWPORTS[2]]) {
    await page.setViewportSize(viewport);
    await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
    await stabilizePage(page);

    const label = `shell-admin@${viewport.width}`;
    await expect.soft(page).toHaveScreenshot(`shell-admin-${viewport.width}.png`, {
      fullPage: true,
    });
    await expectNoHorizontalOverflow(page, label);
    if (viewport.width === 390 || viewport.width === 1440) {
      const axe = await runAxeAudit(page);
      if (axe.length > 0) auditReport[label] = axe;
      expect.soft(axe, `Violações axe WCAG em ${label}`).toEqual([]);
    }
  }

  await page.setViewportSize({ width: 1366, height: 768 });
  await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
  await stabilizePage(page);
  await expect.soft(page).toHaveScreenshot('shell-admin-1366.png', { fullPage: true });

  const navOverflow = await page.locator('#main-navigation nav.main-nav').evaluate((nav) => ({
    scrollHeight: nav.scrollHeight,
    clientHeight: nav.clientHeight,
  }));
  expect(
    navOverflow.scrollHeight,
    `Scroll vertical na navegação (${navOverflow.scrollHeight} > ${navOverflow.clientHeight})`,
  ).toBeLessThanOrEqual(navOverflow.clientHeight);

  const sidebarOverflow = await page.locator('#main-navigation').evaluate((sidebar) => ({
    scrollHeight: sidebar.scrollHeight,
    clientHeight: sidebar.clientHeight,
  }));
  expect(
    sidebarOverflow.scrollHeight,
    `Scroll vertical na barra lateral (${sidebarOverflow.scrollHeight} > ${sidebarOverflow.clientHeight})`,
  ).toBeLessThanOrEqual(sidebarOverflow.clientHeight);

  // Worst case: each group in turn, with all its children shown, must still fit without scrolling.
  // Exception accepted by the coordinator (26/11/2026): «Gestão» aberto pode exceder a altura e a
  // barra lateral rola; o menu fechado continua sem scroll (asserções acima).
  const toggles = page.locator('.nav-group-toggle');
  for (let index = 0; index < (await toggles.count()); index++) {
    const toggle = toggles.nth(index);
    if ((await toggle.getAttribute('aria-expanded')) === 'false') await toggle.click();
    await stabilizePage(page);
    const overflow = await page.locator('#main-navigation nav.main-nav').evaluate((nav) => ({
      scrollHeight: nav.scrollHeight,
      clientHeight: nav.clientHeight,
    }));
    const label = ((await toggle.textContent()) ?? '').trim();
    if (label !== 'Gestão') {
      expect(overflow.scrollHeight, `Scroll vertical com ${label} aberto`).toBeLessThanOrEqual(
        overflow.clientHeight,
      );
    }
    expect
      .soft(await page.locator('.nav-group-toggle[aria-expanded="true"]').count())
      .toBeLessThanOrEqual(1);
  }
  // Capture the single management group with all its children shown.
  const management = page.getByRole('button', { name: 'Gestão' });
  if ((await management.getAttribute('aria-expanded')) === 'false') await management.click();
  await stabilizePage(page);
  await expect.soft(page).toHaveScreenshot('shell-admin-1366-grupo-aberto.png', {
    fullPage: true,
  });

  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole('button', { name: 'Abrir menu' }).click();
  await expect(page.getByRole('navigation', { name: 'Navegação principal' })).toBeVisible();
  await stabilizePage(page);
  await expect.soft(page).toHaveScreenshot('shell-admin-mobile-aberto-390.png', {
    fullPage: true,
  });

  api.assertClean();
  expect(auditReport).toEqual({});
});
