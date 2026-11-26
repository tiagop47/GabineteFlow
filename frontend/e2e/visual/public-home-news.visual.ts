import { expect, test, type Locator, type Page, type Route } from '@playwright/test';
import {
  auditResponsiveLayout,
  expectNoHorizontalOverflow,
  runAxeAudit,
  stabilizePage,
  VISUAL_VIEWPORTS,
} from './audit';

const FIXED_NOW = '2026-10-15T10:30:00.000Z'; // 11:30 Europe/Lisbon (WEST, UTC+1)
const SLUG_PRIMARY = 'clinica-aurora';
const SLUG_SECONDARY = 'clinica-brisa';

const SYNTHETIC_AVATAR_SVG = `<svg xmlns="http://www.w3.org/2000/svg" width="240" height="240" viewBox="0 0 240 240">
  <rect width="240" height="240" fill="#e6f0ed"/>
  <circle cx="120" cy="88" r="38" fill="#244f46"/>
  <path d="M56 216c0-38 28-64 64-64s64 26 64 64" fill="#244f46"/>
</svg>`;

interface PublicNewsItemFixture {
  id: string;
  title: string;
  body: string;
  publishedAt: string;
}

interface PublicHomeWithNewsFixture {
  clinicName: string;
  slug: string;
  timeZone: string;
  tagline: string | null;
  about: string | null;
  intro: string | null;
  contacts: {
    addressLine: string | null;
    postalCode: string | null;
    city: string | null;
    phone: string | null;
    email: string | null;
    openingHours: string | null;
  } | null;
  highlights: string[];
  services: {
    id: string;
    name: string;
    durationMinutes: number;
    description: string | null;
    category: string | null;
  }[];
  team: {
    id: string;
    name: string;
    imageUrl: string | null;
  }[];
  equipment: {
    id: string;
    name: string;
    description: string | null;
  }[];
  news: PublicNewsItemFixture[];
  bookingAvailable: boolean;
  bookingPaused?: boolean;
}

interface PortalRequestsFixture {
  timeZone: string;
  items: {
    id: string;
    startsAt: string;
    serviceName: string;
    practitionerName: string;
    status: 'Pending' | 'Accepted' | 'Cancelled' | 'Completed' | 'NoShow';
  }[];
  hasMore: boolean;
}

const PUBLISHED_NEWS_FIXTURE: PublicNewsItemFixture[] = [
  {
    id: 'news-2',
    title: 'Alargamento do horário de sábado',
    body: 'A partir deste mês atendemos também aos sábados de manhã entre as 09:00 e as 13:00.',
    publishedAt: '2026-10-14T16:00:00.000Z',
  },
  {
    id: 'news-1',
    title: 'Nova sala de reabilitação funcional',
    body: 'Já está disponível o novo espaço dedicado à recuperação pós-operatória e mobilidade.',
    publishedAt: '2026-10-10T09:00:00.000Z',
  },
];

const HOME_PRIMARY_FIXTURE: PublicHomeWithNewsFixture = {
  clinicName: 'Clínica Aurora · Aveiro',
  slug: SLUG_PRIMARY,
  timeZone: 'Europe/Lisbon',
  tagline: 'Fisioterapia e reabilitação perto de si',
  about: 'Acompanhamento clínico individualizado em ambiente tranquilo e acessível.',
  intro: 'Consulte as novidades da clínica e marque a sua próxima sessão online.',
  contacts: {
    addressLine: 'Rua Central de Exemplo, 42',
    postalCode: '3800-000',
    city: 'Aveiro',
    phone: '+351 234 000 000',
    email: 'contacto@aurora-exemplo.pt',
    openingHours: 'Segunda a sexta: 09:00–19:00\nSábado: 09:00–13:00',
  },
  highlights: ['Equipa certificada', 'Acesso facilitado'],
  services: [
    {
      id: 'srv-fisio-aurora',
      name: 'Fisioterapia Respiratória',
      durationMinutes: 45,
      description: 'Avaliação e acompanhamento respiratório individual.',
      category: 'Fisioterapia',
    },
    {
      id: 'srv-fisio-aurora-2',
      name: 'Fisioterapia Desportiva',
      durationMinutes: 40,
      description: 'Recuperação funcional orientada para desporto.',
      category: 'Fisioterapia',
    },
    {
      id: 'srv-fisio-aurora-3',
      name: 'Fisioterapia Neurológica',
      durationMinutes: 50,
      description: 'Reabilitação motora e neurológica individualizada.',
      category: 'Fisioterapia',
    },
    {
      id: 'srv-pilates-aurora',
      name: 'Pilates Clínico',
      durationMinutes: 50,
      description: 'Sessão orientada para postura e estabilidade lombar.',
      category: 'Reabilitação',
    },
  ],
  team: [
    {
      id: 'prac-ines',
      name: 'Dra. Inês Peixoto',
      imageUrl: `/api/public/booking/${SLUG_PRIMARY}/images/prac-ines`,
    },
    {
      id: 'prac-tiago',
      name: 'Dr. Tiago Nogueira',
      imageUrl: null,
    },
  ],
  equipment: [
    {
      id: 'eq-aurora-1',
      name: 'Ondas de Choque',
      description: 'Equipamento clínico de reabilitação.',
    },
    {
      id: 'eq-aurora-2',
      name: 'Laser Terapêutico',
      description: 'Terapia por laser de baixa intensidade.',
    },
  ],
  news: PUBLISHED_NEWS_FIXTURE,
  bookingAvailable: true,
  bookingPaused: false,
};

const HOME_SECONDARY_FIXTURE: PublicHomeWithNewsFixture = {
  ...HOME_PRIMARY_FIXTURE,
  clinicName: 'Clínica Brisa · Braga',
  slug: SLUG_SECONDARY,
  tagline: 'Cuidados de saúde e movimento em Braga',
  news: [
    {
      id: 'news-brisa-1',
      title: 'Sessões de avaliação abertas em novembro',
      body: 'Novos horários disponíveis para avaliação funcional inicial.',
      publishedAt: '2026-10-12T10:00:00.000Z',
    },
  ],
};

const PORTAL_REQUESTS_OWN_FIXTURE: PortalRequestsFixture = {
  timeZone: 'Europe/Lisbon',
  items: [
    {
      id: 'req-aurora-upcoming',
      startsAt: '2026-10-16T13:00:00.000Z', // 14:00 Europe/Lisbon
      serviceName: 'Fisioterapia Respiratória',
      practitionerName: 'Dra. Inês Peixoto',
      status: 'Pending',
    },
    {
      id: 'req-aurora-past',
      startsAt: '2026-10-12T10:00:00.000Z', // 11:00 Europe/Lisbon
      serviceName: 'Pilates Clínico',
      practitionerName: 'Dr. Tiago Nogueira',
      status: 'Completed',
    },
  ],
  hasMore: false,
};

const PORTAL_REQUESTS_SENTINEL_FIXTURE: PortalRequestsFixture = {
  timeZone: 'Europe/Lisbon',
  items: [
    {
      id: 'req-sentinel-private-1',
      startsAt: '2026-10-17T14:00:00.000Z', // 15:00 Europe/Lisbon
      serviceName: 'Consulta Sentinela Privada Aurora',
      practitionerName: 'Dra. Beatriz Sentinela',
      status: 'Pending',
    },
  ],
  hasMore: false,
};

interface PublicHomeNewsMockOptions {
  homes?: Record<string, PublicHomeWithNewsFixture>;
  portalStatusBySlug?: Record<string, 200 | 401>;
  portalRequestsBySlug?: Record<string, PortalRequestsFixture>;
  deferPortalRequestsForSlug?: string;
}

interface PublicHomeNewsMockController {
  readonly unmockedRequests: string[];
  readonly portalRequestUrls: string[];
  waitForDeferredPortalRequest(): Promise<void>;
  releaseDeferredPortalRequest(): Promise<void>;
  assertClean(): void;
}

async function installPublicHomeNewsMock(
  page: Page,
  options: PublicHomeNewsMockOptions = {},
): Promise<PublicHomeNewsMockController> {
  const homes: Record<string, PublicHomeWithNewsFixture> = {
    [SLUG_PRIMARY]: HOME_PRIMARY_FIXTURE,
    [SLUG_SECONDARY]: HOME_SECONDARY_FIXTURE,
    ...(options.homes ?? {}),
  };
  const portalStatusBySlug = options.portalStatusBySlug ?? { [SLUG_PRIMARY]: 401 };
  const portalRequestsBySlug = options.portalRequestsBySlug ?? {
    [SLUG_PRIMARY]: PORTAL_REQUESTS_OWN_FIXTURE,
  };
  const unmockedRequests: string[] = [];
  const portalRequestUrls: string[] = [];
  const deferredReleases: (() => Promise<void>)[] = [];
  let resolveDeferredArrived: (() => void) | null = null;
  const deferredArrived = new Promise<void>((resolve) => {
    resolveDeferredArrived = resolve;
  });

  await page.clock.setFixedTime(new Date(FIXED_NOW));
  await page.addInitScript(() => {
    try {
      localStorage.setItem('gf.installApp.dismissed', '1');
      sessionStorage.removeItem('gabineteflow.screen-lock');
    } catch {
      // Storage unavailable.
    }
  });

  const fulfillPortalRequests = async (route: Route, slug: string) => {
    const status = portalStatusBySlug[slug] ?? 401;
    if (status === 200) {
      await route.fulfill({
        status: 200,
        headers: { 'Cache-Control': 'no-store' },
        json: portalRequestsBySlug[slug] ?? PORTAL_REQUESTS_OWN_FIXTURE,
      });
      return;
    }
    await route.fulfill({
      status: 401,
      headers: { 'Cache-Control': 'no-store' },
      json: { code: 'Unauthorized' },
    });
  };

  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const method = request.method();
    const url = new URL(request.url());
    const path = url.pathname;

    if (method === 'GET' && path === '/api/public/branding') {
      await route.fulfill({ json: { name: 'Clínica Aurora' } });
      return;
    }
    if (method === 'GET' && path === '/api/auth/csrf') {
      await route.fulfill({ json: { token: 'csrf-synthetic-token' } });
      return;
    }
    if (method === 'GET' && path === '/api/auth/me') {
      await route.fulfill({ status: 401, json: { code: 'Unauthorized' } });
      return;
    }

    const homeMatch = /^\/api\/public\/booking\/([^/]+)\/home$/.exec(path);
    if (method === 'GET' && homeMatch) {
      const slug = decodeURIComponent(homeMatch[1]);
      const fixture = homes[slug];
      if (!fixture) {
        await route.fulfill({
          status: 404,
          headers: { 'Cache-Control': 'no-store' },
          json: { code: 'NotFound' },
        });
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { 'Cache-Control': 'no-store' },
        json: fixture,
      });
      return;
    }

    const bookingContextMatch = /^\/api\/public\/booking\/([^/]+)$/.exec(path);
    if (method === 'GET' && bookingContextMatch) {
      const slug = decodeURIComponent(bookingContextMatch[1]);
      const fixture = homes[slug];
      if (!fixture) {
        await route.fulfill({
          status: 404,
          headers: { 'Cache-Control': 'no-store' },
          json: { code: 'NotFound' },
        });
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { 'Cache-Control': 'no-store' },
        json: {
          clinicName: fixture.clinicName,
          privacyNotice: 'Aviso de privacidade sintético para testes.',
        },
      });
      return;
    }

    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+\/privacy$/.test(path)) {
      await route.fulfill({
        status: 200,
        headers: { 'Cache-Control': 'no-store' },
        json: { privacyNotice: 'Aviso de privacidade sintético para testes.' },
      });
      return;
    }

    if (
      method === 'GET' &&
      (/^\/api\/public\/booking\/[^/]+\/images\/[^/]+$/.test(path) ||
        /^\/api\/public\/booking\/[^/]+\/practitioners\/[^/]+\/photo$/.test(path))
    ) {
      await route.fulfill({
        status: 200,
        contentType: 'image/svg+xml',
        body: SYNTHETIC_AVATAR_SVG,
      });
      return;
    }

    if (method === 'POST' && path === '/api/patient-portal/session/logout') {
      for (const slugKey of Object.keys(portalStatusBySlug)) {
        portalStatusBySlug[slugKey] = 401;
      }
      await route.fulfill({
        status: 204,
        headers: { 'Cache-Control': 'no-store' },
      });
      return;
    }

    const equipmentAvailabilityMatch =
      /^\/api\/public\/booking\/([^/]+)\/equipment-availability$/.exec(path);
    if (method === 'GET' && equipmentAvailabilityMatch) {
      await route.fulfill({ json: [] });
      return;
    }

    const portalRequestsMatch = /^\/api\/patient-portal\/session\/([^/]+)\/requests$/.exec(path);
    if (method === 'GET' && portalRequestsMatch) {
      const slug = decodeURIComponent(portalRequestsMatch[1]);
      portalRequestUrls.push(`${path}${url.search}`);
      if (options.deferPortalRequestsForSlug === slug) {
        resolveDeferredArrived?.();
        await new Promise<void>((resolve) => {
          deferredReleases.push(async () => {
            await fulfillPortalRequests(route, slug).catch(() => undefined);
            resolve();
          });
        });
        return;
      }
      await fulfillPortalRequests(route, slug);
      return;
    }

    const portalPacksMatch = /^\/api\/public\/patient-portal\/([^/]+)\/packs$/.exec(path);
    if (method === 'GET' && portalPacksMatch) {
      const slug = decodeURIComponent(portalPacksMatch[1]);
      const status = portalStatusBySlug[slug] ?? 401;
      await route.fulfill({
        status,
        headers: { 'Cache-Control': 'no-store' },
        json: status === 200 ? [] : { code: 'Unauthorized' },
      });
      return;
    }

    const portalEquipmentMatch = /^\/api\/public\/patient-portal\/([^/]+)\/equipment$/.exec(path);
    if (method === 'GET' && portalEquipmentMatch) {
      const slug = decodeURIComponent(portalEquipmentMatch[1]);
      const status = portalStatusBySlug[slug] ?? 401;
      await route.fulfill({
        status,
        headers: { 'Cache-Control': 'no-store' },
        json:
          status === 200
            ? { items: [], generatedAt: '2026-11-22T12:00:00Z' }
            : { code: 'Unauthorized' },
      });
      return;
    }

    const portalSessionMatch = /^\/api\/patient-portal\/session\/([^/]+)$/.exec(path);
    if (method === 'GET' && portalSessionMatch) {
      const slug = decodeURIComponent(portalSessionMatch[1]);
      const status = portalStatusBySlug[slug] ?? 401;
      await route.fulfill({
        status,
        headers: { 'Cache-Control': 'no-store' },
        json: status === 200 ? { token: 'synthetic-portal-token' } : { code: 'Unauthorized' },
      });
      return;
    }

    unmockedRequests.push(`${method} ${path}`);
    await route.fulfill({
      status: 599,
      contentType: 'application/json',
      body: JSON.stringify({ message: `Unmocked API call: ${method} ${path}` }),
    });
  });

  return {
    unmockedRequests,
    portalRequestUrls,
    async waitForDeferredPortalRequest() {
      await deferredArrived;
    },
    async releaseDeferredPortalRequest() {
      while (deferredReleases.length > 0) {
        const release = deferredReleases.pop();
        if (release) await release();
      }
    },
    assertClean() {
      expect(unmockedRequests, 'Chamadas /api/ não simuladas detetadas').toEqual([]);
    },
  };
}

async function expectVisibleFocus(control: Locator): Promise<void> {
  await expect(control).toBeFocused();
  await expect(control).toHaveCSS('outline-style', 'solid');
  await expect(control).toHaveCSS('outline-width', '2px');
}

test.describe('Entrada pública /g/:slug — novidades e área de cliente', () => {
  test('visitante anónimo (401 nos pedidos) vê novidades por ordem recente e ligações públicas', async ({
    page,
  }) => {
    const errors: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));

    const mock = await installPublicHomeNewsMock(page, {
      portalStatusBySlug: { [SLUG_PRIMARY]: 401 },
    });

    const orderedViewports = [...VISUAL_VIEWPORTS].sort((a, b) => b.width - a.width);
    await page.setViewportSize(orderedViewports[0]);
    await page.goto(`/g/${SLUG_PRIMARY}`);

    await expect(
      page.getByRole('heading', { level: 1, name: HOME_PRIMARY_FIXTURE.clinicName }),
    ).toBeVisible();

    const hero = page.locator('section[aria-labelledby="home-hero-title"]');
    await expect(hero.getByText('Marcação online disponível · Aveiro')).toBeVisible();
    await expect(hero.getByRole('link', { name: 'Marcar', exact: true })).toBeVisible();
    await expect(hero.getByRole('link', { name: 'Ver serviços' })).toBeVisible();
    const teamCta = page.getByRole('link', { name: /Marcar com Inês.*Dra\. Inês Peixoto/ });
    await expect(teamCta).toBeVisible();
    await expect(teamCta).toHaveText(/Marcar com Inês/);

    const newsHeading = page.getByRole('heading', { name: 'Novidades' });
    await expect(newsHeading).toBeVisible();
    await expect(page.getByText(PUBLISHED_NEWS_FIXTURE[0].title)).toBeVisible();
    await expect(page.getByText(PUBLISHED_NEWS_FIXTURE[0].body)).toBeVisible();
    await expect(page.getByText(PUBLISHED_NEWS_FIXTURE[1].title)).toBeVisible();

    // Newest published news item must appear before older item in DOM order.
    const bodyText = await page.getByRole('main').innerText();
    expect(bodyText.indexOf(PUBLISHED_NEWS_FIXTURE[0].title)).toBeGreaterThan(-1);
    expect(bodyText.indexOf(PUBLISHED_NEWS_FIXTURE[1].title)).toBeGreaterThan(
      bodyText.indexOf(PUBLISHED_NEWS_FIXTURE[0].title),
    );

    // Anonymous / 401 visitor must never see private portal section or request data.
    await expect(page.getByRole('heading', { name: 'Os meus pedidos' })).toHaveCount(0);
    await expect(page.getByText('Aguarda confirmação')).toHaveCount(0);

    // Existing direct booking and account links stay intact.
    await expect(page.locator(`a[href="/marcar/${SLUG_PRIMARY}"]`).first()).toBeVisible();
    await expect(page.locator(`a[href="/marcar/${SLUG_PRIMARY}/conta"]`).first()).toBeVisible();

    for (const viewport of orderedViewports) {
      await page.setViewportSize(viewport);
      await stabilizePage(page);
      const label = `novidades-visitante@${viewport.width}`;
      await expectNoHorizontalOverflow(page, label);
      await expect(page).toHaveScreenshot(`public-home-news-visitante-${viewport.width}.png`, {
        fullPage: true,
      });
      if (viewport.width === 390 || viewport.width === 1440) {
        if (viewport.width === 390) {
          expect(await auditResponsiveLayout(page), `Layout responsivo em ${label}`).toEqual([]);
        }
        expect(await runAxeAudit(page), `Violações axe WCAG em ${label}`).toEqual([]);
      }
    }

    expect(errors).toEqual([]);
    mock.assertClean();
  });

  test('sessão verificada no mesmo gabinete mostra novidades, pedidos próprios, ligações e foco por teclado', async ({
    page,
  }) => {
    const errors: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));

    const mock = await installPublicHomeNewsMock(page, {
      portalStatusBySlug: { [SLUG_PRIMARY]: 200 },
      portalRequestsBySlug: { [SLUG_PRIMARY]: PORTAL_REQUESTS_OWN_FIXTURE },
    });

    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`/g/${SLUG_PRIMARY}`);

    await expect(
      page.getByRole('heading', { level: 1, name: HOME_PRIMARY_FIXTURE.clinicName }),
    ).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Novidades' })).toBeVisible();

    const ownRequestsSection = page.getByRole('region', { name: 'Os meus pedidos' });
    await expect(ownRequestsSection).toBeVisible();
    await expect(
      ownRequestsSection.getByRole('heading', { name: 'Os meus pedidos' }),
    ).toBeVisible();
    await expect(ownRequestsSection.getByText('Fisioterapia Respiratória')).toBeVisible();
    await expect(ownRequestsSection.getByText('Dra. Inês Peixoto')).toBeVisible();
    await expect(ownRequestsSection.getByText('Aguarda confirmação')).toBeVisible();
    await expect(ownRequestsSection.getByText('Concluído')).toBeVisible();

    // Private endpoint queried with page=1 for the same venue slug.
    expect(
      mock.portalRequestUrls.some(
        (u) => u === `/api/patient-portal/session/${SLUG_PRIMARY}/requests?page=1`,
      ),
    ).toBe(true);

    // Direct booking and account links preserved.
    await expect(page.locator(`a[href^="/marcar/${SLUG_PRIMARY}"]`).first()).toBeVisible();
    await expect(page.locator(`a[href="/marcar/${SLUG_PRIMARY}/conta"]`).first()).toBeVisible();

    // Basic keyboard navigation from skip link / main content.
    await page.getByRole('main').focus();
    await page.keyboard.press('Tab');
    const focusedLink = page.locator('main a:focus, main button:focus').first();
    await expectVisibleFocus(focusedLink);

    // Mobile viewport check (390px).
    await page.setViewportSize({ width: 390, height: 844 });
    await stabilizePage(page);
    await expectNoHorizontalOverflow(page, 'novidades-autenticado@390');
    expect(await auditResponsiveLayout(page)).toEqual([]);
    expect(await runAxeAudit(page)).toEqual([]);

    expect(errors).toEqual([]);
    mock.assertClean();
  });

  test('marcação pausada mantém página publicada, novidades, conta e histórico autenticado sem CTA de marcação', async ({
    page,
  }) => {
    const errors: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));

    const pausedHome: PublicHomeWithNewsFixture = {
      ...HOME_PRIMARY_FIXTURE,
      bookingAvailable: false,
      bookingPaused: true,
    };

    const mock = await installPublicHomeNewsMock(page, {
      homes: { [SLUG_PRIMARY]: pausedHome },
      portalStatusBySlug: { [SLUG_PRIMARY]: 200 },
      portalRequestsBySlug: { [SLUG_PRIMARY]: PORTAL_REQUESTS_OWN_FIXTURE },
    });

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`/g/${SLUG_PRIMARY}`);

    await expect(
      page.getByRole('heading', { level: 1, name: HOME_PRIMARY_FIXTURE.clinicName }),
    ).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Novidades' })).toBeVisible();
    await expect(page.getByText(PUBLISHED_NEWS_FIXTURE[0].title)).toBeVisible();

    // Paused booking message visible (role=status); direct booking links and sticky booking bar absent.
    await expect(
      page.getByRole('status').filter({
        hasText: /Os novos pedidos de marcação online estão temporariamente em pausa\./i,
      }),
    ).toBeVisible();
    await expect(page.locator(`a[href="/marcar/${SLUG_PRIMARY}"]`)).toHaveCount(0);
    await expect(page.locator(`a[href="/marcar/${SLUG_PRIMARY}?conta=1"]`)).toHaveCount(0);
    await expect(page.getByRole('link', { name: /^Marcar$/i })).toHaveCount(0);

    // Account link and authenticated historical requests remain accessible while paused.
    await expect(page.locator(`a[href="/marcar/${SLUG_PRIMARY}/conta"]`).first()).toBeVisible();
    const ownRequestsSection = page.getByRole('region', { name: 'Os meus pedidos' });
    await expect(ownRequestsSection).toBeVisible();
    await expect(
      ownRequestsSection.getByRole('heading', { name: 'Os meus pedidos' }),
    ).toBeVisible();
    await expect(ownRequestsSection.getByText('Concluído')).toBeVisible();

    await stabilizePage(page);
    await expectNoHorizontalOverflow(page, 'novidades-pausada@390');
    expect(await auditResponsiveLayout(page)).toEqual([]);
    expect(await runAxeAudit(page)).toEqual([]);

    expect(errors).toEqual([]);
    mock.assertClean();
  });

  test('resposta atrasada do gabinete anterior não contamina outro gabinete após navegação', async ({
    page,
  }) => {
    const errors: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));

    const mock = await installPublicHomeNewsMock(page, {
      portalStatusBySlug: {
        [SLUG_PRIMARY]: 200,
        [SLUG_SECONDARY]: 401,
      },
      portalRequestsBySlug: { [SLUG_PRIMARY]: PORTAL_REQUESTS_SENTINEL_FIXTURE },
      deferPortalRequestsForSlug: SLUG_PRIMARY,
    });

    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`/g/${SLUG_PRIMARY}`);
    await expect(
      page.getByRole('heading', { level: 1, name: HOME_PRIMARY_FIXTURE.clinicName }),
    ).toBeVisible();
    await mock.waitForDeferredPortalRequest();

    // Navigate to a different clinic before the first clinic's private requests response arrives.
    await page.goto(`/g/${SLUG_SECONDARY}`);
    await expect(
      page.getByRole('heading', { level: 1, name: HOME_SECONDARY_FIXTURE.clinicName }),
    ).toBeVisible();

    // Release the stale in-flight response from the first clinic.
    await mock.releaseDeferredPortalRequest();
    await page.waitForTimeout(150);

    // Secondary clinic (401) must remain free of primary clinic's private requests.
    await expect(page.getByRole('region', { name: 'Os meus pedidos' })).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Os meus pedidos' })).toHaveCount(0);
    await expect(page.getByText('Consulta Sentinela Privada Aurora')).toHaveCount(0);
    await expect(page.getByText('Dra. Beatriz Sentinela')).toHaveCount(0);
    await expect(page.getByText('Aguarda confirmação')).toHaveCount(0);

    expect(errors).toEqual([]);
    mock.assertClean();
  });

  test('logout na área de cliente limpa imediatamente os pedidos privados noutro separador do mesmo gabinete', async ({
    context,
  }) => {
    const sharedPortalStatus: Record<string, 200 | 401> = { [SLUG_PRIMARY]: 200 };
    const homeErrors: string[] = [];
    const accountErrors: string[] = [];

    const homePage = await context.newPage();
    const accountPage = await context.newPage();
    homePage.on('pageerror', (error) => homeErrors.push(error.message));
    accountPage.on('pageerror', (error) => accountErrors.push(error.message));

    const homeMock = await installPublicHomeNewsMock(homePage, {
      portalStatusBySlug: sharedPortalStatus,
      portalRequestsBySlug: { [SLUG_PRIMARY]: PORTAL_REQUESTS_SENTINEL_FIXTURE },
    });
    const accountMock = await installPublicHomeNewsMock(accountPage, {
      portalStatusBySlug: sharedPortalStatus,
      portalRequestsBySlug: { [SLUG_PRIMARY]: PORTAL_REQUESTS_SENTINEL_FIXTURE },
    });

    await homePage.setViewportSize({ width: 1440, height: 900 });
    await homePage.goto(`/g/${SLUG_PRIMARY}`);
    await expect(
      homePage.getByRole('heading', { level: 1, name: HOME_PRIMARY_FIXTURE.clinicName }),
    ).toBeVisible();

    const ownRequestsSection = homePage.getByRole('region', { name: 'Os meus pedidos' });
    await expect(ownRequestsSection).toBeVisible();
    await expect(ownRequestsSection.getByText('Consulta Sentinela Privada Aurora')).toBeVisible();
    await expect(ownRequestsSection.getByText('Dra. Beatriz Sentinela')).toBeVisible();

    await accountPage.setViewportSize({ width: 1440, height: 900 });
    await accountPage.goto(`/marcar/${SLUG_PRIMARY}/conta`);
    const logoutButton = accountPage.getByRole('button', { name: 'Terminar sessão' });
    await expect(logoutButton).toBeVisible();

    await logoutButton.click();
    await expect(logoutButton).toHaveCount(0);

    // Home tab on the same slug must immediately drop the private section while keeping public content.
    await expect(homePage.getByRole('region', { name: 'Os meus pedidos' })).toHaveCount(0);
    await expect(homePage.getByRole('heading', { name: 'Os meus pedidos' })).toHaveCount(0);
    await expect(homePage.getByText('Consulta Sentinela Privada Aurora')).toHaveCount(0);
    await expect(homePage.getByText('Dra. Beatriz Sentinela')).toHaveCount(0);
    await expect(
      homePage.getByRole('heading', { level: 1, name: HOME_PRIMARY_FIXTURE.clinicName }),
    ).toBeVisible();
    await expect(homePage.getByRole('heading', { name: 'Novidades' })).toBeVisible();

    expect(homeErrors).toEqual([]);
    expect(accountErrors).toEqual([]);
    homeMock.assertClean();
    accountMock.assertClean();
  });
});
