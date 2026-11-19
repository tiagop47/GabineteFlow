import { expect, test } from '@playwright/test';

for (const width of [390, 1024, 1440]) {
  test(`entrada da equipa a ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 667 });
    let attempts = 0;
    await page.route('**/api/**', async (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path === '/api/auth/login') attempts++;
      if (path === '/api/public/branding') {
        await route.fulfill({ json: { name: 'Gabinete de teste' } });
      } else if (path === '/api/auth/csrf') {
        await route.fulfill({ json: { token: 'teste' } });
      } else {
        await route.fulfill({ status: 401, json: {} });
      }
    });
    await page.goto('/entrar');
    const submit = page.getByRole('button', { name: 'Entrar no gabinete' });
    await expect(submit).toBeInViewport({ ratio: 1 });
    await submit.click();
    const user = page.getByLabel('Utilizador', { exact: true });
    const password = page.getByLabel('Palavra-passe', { exact: true });
    await expect(user).toHaveAccessibleDescription('Indique o seu utilizador.');
    await expect(password).toHaveAccessibleDescription('Indique a sua palavra-passe.');
    expect(attempts).toBe(0);
    await user.fill('teste');
    await user.press('Tab');
    await expect(password).toBeFocused();
    await password.fill('teste');
    await password.press('Enter');
    await expect(
      page
        .getByRole('alert')
        .filter({ hasText: 'A sessão terminou ou os dados de acesso não estão corretos.' }),
    ).toBeVisible();
    expect(attempts).toBe(1);
    await expect(user).toHaveValue('teste');
  });
}
