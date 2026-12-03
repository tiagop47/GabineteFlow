import { expect, test } from '@playwright/test';
import { EDGE_VIEWPORTS, expectNoHorizontalOverflow, runAxeAudit, stabilizePage } from './audit';
import { LEADER_USER, RECEPTION_USER } from './fixtures';
import { installMockApi } from './mock-api';

for (const viewport of EDGE_VIEWPORTS) {
  test(`Contacto de suporte a ${viewport.width} px`, async ({ page }) => {
    await page.setViewportSize(viewport);
    const api = await installMockApi(page, { role: 'leader' });
    await page.route('**/api/auth/me', (route) =>
      route.fulfill({
        json: {
          ...LEADER_USER,
          supportContact: {
            displayName: 'Suporte GabineteFlow',
            phone: '+351210000000',
            whatsapp: '+351910000000',
            email: 'suporte@example.test',
            schedule: 'Dias úteis, 9h–19h',
          },
        },
      }),
    );
    await page.goto('/hoje');
    await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
    if (viewport.width === 390) await page.getByRole('button', { name: 'Abrir menu' }).click();
    const entry = page.getByRole('button', { name: 'Precisa de ajuda?' });
    await expect(entry).toBeVisible({ timeout: 5000 });
    expect((await entry.boundingBox())!.height).toBeGreaterThanOrEqual(44);
    await entry.click();
    const dialog = page.getByRole('dialog', { name: 'Precisa de ajuda?' });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByRole('button', { name: 'Fechar' })).toBeFocused();
    // One modal at a time: the drawer stops announcing itself as a modal dialog under the support dialog.
    await expect(page.locator('[aria-modal="true"], dialog[open]')).toHaveCount(1);
    await expect(page.getByRole('dialog')).toHaveCount(1);
    for (const control of await dialog.getByRole('link').or(dialog.getByRole('button')).all()) {
      const { width, height } = (await control.boundingBox())!;
      expect(width).toBeGreaterThanOrEqual(44);
      expect(height).toBeGreaterThanOrEqual(44);
    }
    await page.keyboard.press('Tab');
    await expect(dialog.getByRole('link', { name: 'WhatsApp' })).toBeFocused();
    await page.keyboard.press('Shift+Tab');
    await expect(dialog.getByRole('button', { name: 'Fechar' })).toBeFocused();
    await stabilizePage(page);
    await expectNoHorizontalOverflow(page, `support-contact@${viewport.width}`);
    expect(await runAxeAudit(page)).toEqual([]);
    await expect.soft(page).toHaveScreenshot(`support-contact-${viewport.width}.png`);
    await page.keyboard.press('Escape');
    await expect(dialog).toHaveCount(0);
    await expect(entry).toBeFocused();
    api.assertClean();
  });
}

const HIDDEN_CASES = [
  { name: 'líder sem contacto configurado', role: 'leader', user: LEADER_USER },
  {
    name: 'receção, mesmo que recebesse um contacto',
    role: 'reception',
    // The backend never sends it to reception; the UI must not show it even if it did.
    user: {
      ...RECEPTION_USER,
      supportContact: { displayName: 'Suporte GabineteFlow', phone: '+351210000000' },
    },
  },
] as const;

for (const hidden of HIDDEN_CASES) {
  test(`Sem entrada de ajuda: ${hidden.name}`, async ({ page }) => {
    const api = await installMockApi(page, { role: hidden.role });
    await page.route('**/api/auth/me', (route) => route.fulfill({ json: hidden.user }));
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/hoje');
    await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Terminar sessão' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Precisa de ajuda?' })).toHaveCount(0);
    api.assertClean();
  });
}
