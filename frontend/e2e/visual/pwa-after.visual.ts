import { expect, test, chromium, type Browser, type Page } from '@playwright/test';
import { spawn, type ChildProcess } from 'node:child_process';
import { mkdir, mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { stabilizePage } from './audit';
import { PRACTITIONER_USER } from './fixtures';
import { installMockApi } from './mock-api';

// Standalone proof capture with synthetic data; public metadata is covered by backend HTTP tests.
// A real Chromium app window reports display-mode: standalone, unlike setEmulatedMedia.
const EDGE = 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
const BASE = `http://127.0.0.1:${process.env['GF_VISUAL_PORT'] ?? 4317}`;
const PORT = 9341;

async function connectApp(): Promise<{ browser: Browser; page: Page }> {
  let lastError: unknown;
  for (let attempt = 0; attempt < 60; attempt++) {
    try {
      const browser = await chromium.connectOverCDP(`http://127.0.0.1:${PORT}`);
      const page = browser
        .contexts()
        .flatMap((context) => context.pages())
        .find((candidate) => !candidate.url().startsWith('edge://'));
      if (page) return { browser, page };
      await browser.close();
    } catch (error) {
      lastError = error;
    }
    await new Promise((resolve) => setTimeout(resolve, 250));
  }
  throw new Error(`Edge app window did not expose a page: ${String(lastError)}`);
}

const portrait = [
  { name: 'iphone-390x844', width: 390, height: 844, top: 47, bottom: 34 },
  { name: 'android-412x915', width: 412, height: 915, top: 24, bottom: 24 },
];

test('captura depois', async () => {
  test.setTimeout(300_000);
  const profile = await mkdtemp(join(tmpdir(), 'gf-pwa-'));
  const child: ChildProcess = spawn(
    EDGE,
    [
      `--remote-debugging-port=${PORT}`,
      `--user-data-dir=${profile}`,
      '--no-first-run',
      '--no-default-browser-check',
      '--disable-sync',
      `--app=${BASE}/hoje`,
    ],
    {
      stdio: 'ignore',
      env: { ...process.env, PATH: `${process.env['SystemRoot'] ?? 'C:\\Windows'}\\System32` },
    },
  );
  let browser: Browser | undefined;
  try {
    const app = await connectApp();
    browser = app.browser;
    const page = app.page;
    const api = await installMockApi(page, { role: 'leader' });
    await page.addInitScript(() => {
      const original = document.startViewTransition?.bind(document);
      (window as unknown as { viewTransitionCalls: number }).viewTransitionCalls = 0;
      if (original) {
        document.startViewTransition = (callback) => {
          (window as unknown as { viewTransitionCalls: number }).viewTransitionCalls++;
          return original(callback);
        };
      }
    });
    // Desktop app windows keep a scrollbar track; phones overlap it, so hide it in the proof.
    await page.addInitScript(() => {
      document.addEventListener('DOMContentLoaded', () => {
        const style = document.createElement('style');
        style.textContent = '::-webkit-scrollbar { display: none; }';
        document.head.append(style);
      });
    });
    const cdp = await page.context().newCDPSession(page);

    for (const viewport of portrait) {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await cdp.send('Emulation.setSafeAreaInsetsOverride', {
        insets: { top: viewport.top, bottom: viewport.bottom, left: 0, right: 0 },
      });
      await page.goto(`${BASE}/hoje`);
      await page.getByRole('heading', { level: 1, name: 'Hoje' }).waitFor();
      await stabilizePage(page);

      const metrics = await page.evaluate(() => ({
        standalone: matchMedia('(display-mode: standalone)').matches,
        viewport: document.querySelector('meta[name=viewport]')?.getAttribute('content'),
        themeColor: document.querySelector('meta[name=theme-color]')?.getAttribute('content'),
        appleCapable: document
          .querySelector('meta[name="apple-mobile-web-app-capable"]')
          ?.getAttribute('content'),
        mobileCapable: document
          .querySelector('meta[name="mobile-web-app-capable"]')
          ?.getAttribute('content'),
        statusBar: document
          .querySelector('meta[name="apple-mobile-web-app-status-bar-style"]')
          ?.getAttribute('content'),
        colorScheme: document.querySelector('meta[name=color-scheme]')?.getAttribute('content'),
        applicationName: document
          .querySelector('meta[name=application-name]')
          ?.getAttribute('content'),
        splashLinks: document.querySelectorAll('link[rel="apple-touch-startup-image"]').length,
        headInjected: document.documentElement.dataset['gfPwaHead'],
        topbarPaddingTop: getComputedStyle(document.querySelector('.topbar')!).paddingTop,
        mainPaddingBottom: getComputedStyle(document.querySelector('main')!).paddingBottom,
        bodyOverscroll: getComputedStyle(document.body).overscrollBehaviorY,
        htmlOverscroll: getComputedStyle(document.documentElement).overscrollBehaviorY,
        tapHighlight: getComputedStyle(document.querySelector('.menu-button')!)
          .webkitTapHighlightColor,
        // The menu button keeps pan-y for the drawer swipe; other controls get manipulation.
        buttonTouchAction: getComputedStyle(document.querySelector('.establishment-switcher-btn')!)
          .touchAction,
        topbarPosition: getComputedStyle(document.querySelector('.topbar')!).position,
        installOffer: document.querySelectorAll('gf-install-app .install-app').length,
      }));
      console.log(JSON.stringify({ viewport: viewport.name, metrics }));
      expect(metrics.standalone).toBe(true);
      expect(metrics.viewport).toContain('viewport-fit=cover');
      expect(metrics.viewport).toContain('interactive-widget=resizes-content');
      expect(metrics.themeColor).toBe('#fffefa');
      expect(metrics.appleCapable).toBe('yes');
      expect(metrics.mobileCapable).toBe('yes');
      expect(metrics.statusBar).toBe('default');
      expect(metrics.colorScheme).toBe('light');
      expect(metrics.applicationName).toBe('GabineteFlow');
      expect(metrics.splashLinks).toBe(72);
      expect(metrics.headInjected).toBeUndefined();
      expect(metrics.topbarPaddingTop).toBe(`${8 + viewport.top}px`);
      expect(metrics.mainPaddingBottom).toBe(`${24 + viewport.bottom}px`);
      expect(metrics.bodyOverscroll).toBe('none');
      expect(metrics.htmlOverscroll).toBe('none');
      expect(metrics.tapHighlight).toBe('rgba(0, 0, 0, 0)');
      expect(metrics.buttonTouchAction).toBe('manipulation');
      expect(metrics.topbarPosition).toBe('sticky');
      expect(metrics.installOffer).toBe(0);

      const dir = `../.local/pwa-nativa/after2/${viewport.name}`;
      await mkdir(dir, { recursive: true });
      await page.screenshot({ path: `${dir}/hoje.png`, animations: 'disabled' });
      await page.locator('.establishment-switcher-btn').click();
      await expect(page.locator('.establishment-dropdown')).toBeVisible();
      expect(
        await page.locator('.establishment-dropdown').evaluate((element) => {
          const box = element.getBoundingClientRect();
          return element.contains(document.elementFromPoint(box.x + box.width / 2, box.y + 20));
        }),
      ).toBe(true);
      await page.screenshot({ path: `${dir}/switcher.png`, animations: 'disabled' });
      await page.locator('.establishment-switcher-btn').click();

      // The sticky header stays at the top while the content scrolls.
      await page.evaluate(() => window.scrollTo(0, 400));
      await expect
        .poll(() => page.locator('.topbar').evaluate((el) => el.getBoundingClientRect().top))
        .toBe(0);
      await page.evaluate(() => window.scrollTo(0, 0));

      await page.getByRole('link', { name: 'Abrir agenda' }).click();
      await page.getByRole('region', { name: 'Agenda de marcações' }).waitFor();
      await stabilizePage(page);
      expect(
        await page.evaluate(
          () => (window as unknown as { viewTransitionCalls: number }).viewTransitionCalls,
        ),
      ).toBeGreaterThan(0);
      await page.screenshot({ path: `${dir}/agenda.png`, animations: 'disabled' });
      expect(
        await page
          .locator('#main')
          .evaluate((element) => getComputedStyle(element).backgroundColor),
      ).toBe(
        await page
          .locator('.topbar')
          .evaluate((element) => getComputedStyle(element).backgroundColor),
      );

      await page.getByRole('button', { name: 'Abrir menu' }).click();
      await page.getByRole('navigation', { name: 'Navegação principal' }).waitFor();
      await stabilizePage(page);
      const sidebarPaddingTop = await page
        .locator('#main-navigation')
        .evaluate((el) => getComputedStyle(el).paddingTop);
      expect(sidebarPaddingTop).toBe(`${16 + viewport.top}px`);
      expect(
        await page
          .locator('.brand-mark img')
          .evaluate((image) => (image as HTMLImageElement).naturalWidth),
      ).toBeGreaterThan(0);
      await page.screenshot({ path: `${dir}/menu.png`, animations: 'disabled' });

      await page.goto(`${BASE}/offline.html`);
      await page.getByRole('heading', { name: 'Sem ligação à Internet' }).waitFor();
      await page.screenshot({ path: `${dir}/offline.png`, animations: 'disabled' });
    }

    // Landscape: side safe areas must be added once, not doubled by the header and main.
    await page.setViewportSize({ width: 844, height: 390 });
    await cdp.send('Emulation.setSafeAreaInsetsOverride', {
      insets: { top: 0, bottom: 21, left: 47, right: 47 },
    });
    await page.goto(`${BASE}/hoje`);
    await page.getByRole('heading', { level: 1, name: 'Hoje' }).waitFor();
    await stabilizePage(page);
    const landscape = await page.evaluate(() => {
      const style = (selector: string) => getComputedStyle(document.querySelector(selector)!);
      const topbar = style('.topbar');
      const main = style('main');
      return {
        topbarLeft: topbar.paddingLeft,
        topbarRight: topbar.paddingRight,
        mainLeft: main.paddingLeft,
        mainRight: main.paddingRight,
        mainBottom: main.paddingBottom,
        overflow: document.documentElement.scrollWidth - window.innerWidth,
      };
    });
    console.log(JSON.stringify({ landscape }));
    expect(landscape.topbarLeft).toBe('63px');
    expect(landscape.topbarRight).toBe('63px');
    expect(landscape.mainLeft).toBe('63px');
    expect(landscape.mainRight).toBe('63px');
    expect(landscape.mainBottom).toBe('45px');
    expect(landscape.overflow).toBeLessThanOrEqual(0);
    await page.screenshot({
      path: '../.local/pwa-nativa/after2/landscape-hoje.png',
      animations: 'disabled',
    });

    await page.getByRole('button', { name: 'Abrir menu' }).click();
    await page.getByRole('navigation', { name: 'Navegação principal' }).waitFor();
    await stabilizePage(page);
    const drawer = await page.locator('#main-navigation').evaluate((el) => {
      const style = getComputedStyle(el);
      return {
        left: style.paddingLeft,
        right: style.paddingRight,
        top: style.paddingTop,
        bottom: style.paddingBottom,
      };
    });
    console.log(JSON.stringify({ drawer }));
    expect(drawer.left).toBe('59px');
    expect(drawer.right).toBe('12px');
    expect(drawer.top).toBe('16px');
    expect(drawer.bottom).toBe('33px');
    const layout = await page.locator('#main-navigation').evaluate((element) => {
      const nav = element.querySelector('.main-nav')!;
      const footer = element.querySelector('.sidebar-bottom')!;
      const identity = element.querySelector('.user-identity')!;
      const lock = element.querySelector('.user-block button')!;
      const brand = element.querySelector('.brand')!;
      return {
        navBottom: nav.getBoundingClientRect().bottom,
        footerTop: footer.getBoundingClientRect().top,
        identityRight: identity.getBoundingClientRect().right,
        lockLeft: lock.getBoundingClientRect().left,
        brandHeight: brand.getBoundingClientRect().height,
        scrollable: nav.scrollHeight > nav.clientHeight,
      };
    });
    expect(layout.navBottom).toBeLessThanOrEqual(layout.footerTop);
    expect(layout.identityRight).toBeLessThanOrEqual(layout.lockLeft);
    expect(layout.brandHeight).toBe(36);
    expect(layout.scrollable).toBe(true);
    await page.screenshot({
      path: '../.local/pwa-nativa/after2/landscape-menu-top.png',
      animations: 'disabled',
    });
    await page.getByRole('navigation', { name: 'Navegação principal' }).evaluate((element) => {
      element.scrollTop = element.scrollHeight;
    });
    await page.screenshot({
      path: '../.local/pwa-nativa/after2/landscape-menu.png',
      animations: 'disabled',
    });

    await page.setViewportSize({ width: 1280, height: 800 });
    await cdp.send('Emulation.setSafeAreaInsetsOverride', {
      insets: { top: 0, bottom: 0, left: 0, right: 0 },
    });
    await page.goto(`${BASE}/hoje`);
    await page.getByRole('heading', { level: 1, name: 'Hoje' }).waitFor();
    await stabilizePage(page);
    await page.screenshot({
      path: '../.local/pwa-nativa/after2/hoje-1280x800.png',
      animations: 'disabled',
    });

    // A staff account without agenda access still has a useful installed start destination.
    await page.route('**/api/auth/me', (route) =>
      route.fulfill({
        json: {
          ...PRACTITIONER_USER,
          capabilities: PRACTITIONER_USER.capabilities?.filter(
            (item) => !item.startsWith('Agenda.'),
          ),
        },
      }),
    );
    await page.goto(`${BASE}/hoje`);
    await expect(page).toHaveURL(`${BASE}/meu-gabinete`);
    await expect(page.locator('gf-personal')).toBeVisible();
    api.assertClean();
  } finally {
    await browser?.close().catch(() => undefined);
    child.kill();
    await rm(profile, { recursive: true, force: true }).catch(() => undefined);
  }
});
