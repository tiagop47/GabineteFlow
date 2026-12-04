const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { chromium } = require("../../../frontend/node_modules/playwright");

(async () => {
  const [origin, work, phase] = process.argv.slice(2);
  const browser = await chromium.launch({
    headless: true,
    channel: process.env.GF_BROWSER_CHANNEL,
  });
  try {
    const context = await browser.newContext({
      // TLS trust is independently checked with curl --cacert; do not modify the user's trust store.
      ignoreHTTPSErrors: true,
      storageState:
        phase === "restart" ? path.join(work, "browser.json") : undefined,
    });
    const page = await context.newPage();
    if (phase === "login") {
      await page.goto(`${origin}/admin/login`);
      await page.locator("#Username").fill("backup-admin");
      await page.locator("#Password").fill("DisposableAdmin123!");
      await Promise.all([
        page.waitForURL("**/admin/metrics"),
        page.getByRole("button", { name: "Entrar no Painel Central" }).click(),
      ]);
    }
    const response = await page.goto(`${origin}/admin/backups`);
    assert.equal(response.status(), 200);
    assert.ok(
      !page.url().includes("/admin/login"),
      "Authenticated session must survive restart",
    );
    if (phase === "login") {
      const desktop = page.viewportSize();
      await page.setViewportSize({ width: 390, height: 740 });
      const menu = page.getByRole("button", { name: "Alternar navegação" });
      const sidebar = page.locator("#sidebarContent");
      const firstLink = sidebar.getByRole("link").first();
      assert.equal(await menu.getAttribute("aria-expanded"), "false");
      await menu.focus();
      await page.keyboard.press("Enter");
      assert.equal(await menu.getAttribute("aria-expanded"), "true");
      await page.keyboard.press("Tab");
      assert.ok(await firstLink.evaluate((link) => link === document.activeElement));
      await page.keyboard.press("Escape");
      assert.equal(await menu.getAttribute("aria-expanded"), "false");
      assert.ok(await sidebar.isHidden());
      assert.ok(await menu.evaluate((button) => button === document.activeElement));
      await page.keyboard.press("Enter");
      assert.equal(await menu.getAttribute("aria-expanded"), "true");
      await page.setViewportSize(desktop);
      assert.ok(await sidebar.isVisible());
      await page.waitForFunction(() =>
        document.getElementById("mobileMenuBtn")?.getAttribute("aria-expanded") === "false",
      );
      await page.setViewportSize({ width: 390, height: 740 });
      assert.ok(await sidebar.isHidden());
      await page.setViewportSize(desktop);
    }
    const cookies = await context.cookies();
    for (const name of [
      "__Host-GabineteFlow-Admin",
      "__Host-GabineteFlow-Admin-CSRF",
    ]) {
      const cookie = cookies.find((item) => item.name === name);
      assert.ok(cookie, `Missing ${name}`);
      assert.ok(cookie.secure && cookie.httpOnly);
      assert.equal(cookie.path, "/");
      assert.equal(cookie.sameSite, "Strict");
      assert.equal(cookie.domain, "localhost");
    }
    for (const asset of [
      "/css/admin.css",
      "/js/admin.js",
      "/lib/chart.umd.js",
    ]) {
      const resource = await context.request.get(`${origin}${asset}`);
      assert.equal(resource.status(), 200, `Missing asset: ${asset}`);
      assert.ok((await resource.body()).length > 1000);
    }
    if (phase === "login") {
      const [company] = JSON.parse(
        fs.readFileSync(path.join(work, "manifest.json"), "utf8"),
      );
      await page.goto(`${origin}/admin/integrations`);
      await page.locator("#tab-btn-usendit").click();
      assert.equal(
        await page.locator("#USenditIntegrationId").inputValue(),
        company.IntegrationId,
      );
      assert.equal(
        await page.locator('[name="USenditOrganizationId"]').count(),
        0,
      );
      await page.locator("#usendit-password-input").fill(company.Secret);
      await Promise.all([
        page.waitForNavigation(),
        page.locator('button[formaction*="SaveUSendit"]').click(),
      ]);
      const saveError = page
        .locator("main span")
        .filter({ hasText: /^Erro ao guardar gateway/ });
      assert.equal(
        await saveError.count(),
        0,
        await saveError.allTextContents(),
      );
      assert.match(
        await page.locator("body").innerText(),
        /guardado com sucesso/,
      );
      const csrf = await page
        .locator('input[name="__RequestVerificationToken"]')
        .first()
        .inputValue();
      const duplicate = await context.request.post(
        `${origin}/admin/api/organizations`,
        {
          headers: { "X-CSRF-TOKEN": csrf },
          data: {
            legalName: "Outra empresa",
            initialEstablishmentName: "Sede",
            timeZone: "Europe/Lisbon",
          },
        },
      );
      assert.equal(duplicate.status(), 409, "A second company must be refused");
      await page.goto(`${origin}/admin/organizations/new`);
      assert.ok(page.url().endsWith("/admin/organizations"));
      await context.storageState({ path: path.join(work, "browser.json") });
    }
    console.log(
      `OK    browser ${phase}: Secure cookies, assets and authenticated Admin`,
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
