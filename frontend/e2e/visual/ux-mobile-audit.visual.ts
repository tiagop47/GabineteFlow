import { expect, test, type Locator, type Page } from '@playwright/test';
import { mkdirSync } from 'node:fs';
import type { Article, ArticleFamily, Patient, TodayView } from '../../src/app/core/models';
import type { PublicHomePage } from '../../src/app/features/online-booking/online-booking-api';
import { runAxeAudit } from './audit';
import {
  ARTICLES_FIXTURE,
  PATIENTS_FIXTURE,
  PUBLIC_HOME_FIXTURE,
  PUBLIC_STORES_FIXTURE,
  TODAY_VIEW_FIXTURE,
} from './fixtures';
import { installMockApi, type MockApiOptions } from './mock-api';

// Geometry regressions for the mobile UX audit (UX-01..UX-07). They assert measured rectangles in a
// real browser instead of screenshots, so a layout that overlaps, clips or shrinks a touch target
// fails with the numbers. Data comes from the shared mock API plus a few local overrides.

const MIN_TARGET = 44;
// One CSS pixel of tolerance for sub-pixel layout rounding.
const EPS = 1;

interface Box {
  top: number;
  bottom: number;
  left: number;
  right: number;
  width: number;
  height: number;
}

const boxOf = (locator: Locator): Promise<Box> =>
  locator.evaluate((element) => {
    const r = element.getBoundingClientRect();
    return {
      top: r.top,
      bottom: r.bottom,
      left: r.left,
      right: r.right,
      width: r.width,
      height: r.height,
    };
  });

const intersects = (a: Box, b: Box): boolean =>
  a.left < b.right - EPS &&
  a.right > b.left + EPS &&
  a.top < b.bottom - EPS &&
  a.bottom > b.top + EPS;

async function open(
  page: Page,
  route: string,
  size: { width: number; height: number },
  options: MockApiOptions = {},
): Promise<void> {
  await installMockApi(page, options);
  await page.setViewportSize(size);
  await page.goto(route);
}

const horizontalOverflow = (page: Page): Promise<number> =>
  page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);

// ---------------------------------------------------------------- UX-01: public booking days

const BOOKING_WIDTHS = [
  { width: 360, height: 800 },
  { width: 390, height: 844 },
  { width: 430, height: 932 },
  { width: 768, height: 1024 },
];

async function openBookingDays(page: Page, size: { width: number; height: number }) {
  await open(page, '/marcar/clinica-tejo', size, { role: 'anonymous' });
  await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
  const strip = page.getByRole('group', { name: 'Dias disponíveis para pesquisa' });
  await expect(strip).toBeVisible();
  await expect(page.getByRole('button', { name: /14:00–14:45/ }).first()).toBeVisible();
  return strip;
}

for (const size of BOOKING_WIDTHS) {
  test(`UX-01 marcação online mostra os 7 dias completos e sem cortes a ${size.width}px`, async ({
    page,
  }) => {
    const strip = await openBookingDays(page, size);
    const days = strip.getByRole('button');
    await expect(days).toHaveCount(7);

    const stripBox = await boxOf(strip);
    const nextSlotBar = page.locator('.booking-next-slot');
    for (let index = 0; index < 7; index++) {
      const day = days.nth(index);
      const box = await boxOf(day);
      const label = await day.innerText();
      expect
        .soft(box.left, `dia ${label} cortado à esquerda`)
        .toBeGreaterThanOrEqual(stripBox.left - EPS);
      expect
        .soft(box.right, `dia ${label} cortado à direita`)
        .toBeLessThanOrEqual(stripBox.right + EPS);
      expect.soft(box.right, `dia ${label} fora do ecrã`).toBeLessThanOrEqual(size.width + EPS);
      expect.soft(box.width, `largura de ${label}`).toBeGreaterThanOrEqual(MIN_TARGET - EPS);
      expect.soft(box.height, `altura de ${label}`).toBeGreaterThanOrEqual(MIN_TARGET - EPS);
      // The label itself must not be clipped inside the button.
      const clipped = await day.evaluate((el) => el.scrollWidth > el.clientWidth + 1);
      expect.soft(clipped, `texto de ${label} cortado`).toBe(false);
    }
    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);

    // The fixed «Próxima vaga» action must not hide a day when the strip is on screen.
    if (await nextSlotBar.isVisible()) {
      const bar = await boxOf(nextSlotBar);
      for (let index = 0; index < 7; index++) {
        const box = await boxOf(days.nth(index));
        expect.soft(intersects(box, bar), `«Próxima vaga» cobre o dia ${index + 1}`).toBe(false);
      }
    }
  });
}

// ---------------------------------------------------------------- UX-02: Today attendance

test('UX-02 Hoje distingue «Na receção · Chegou», «Em atendimento» e hora prevista', async ({
  page,
}) => {
  const expectedInWindow = {
    ...TODAY_VIEW_FIXTURE.agenda.appointments[3],
    id: 'apt-expected-now',
    patientName: 'Marta Esperada Silva',
    startsAt: '2026-10-15T10:15:00.000Z', // 11:15 local, window covers the fixed 11:30 clock
    endsAt: '2026-10-15T11:15:00.000Z',
    status: 'Scheduled' as const,
    attendance: 'Expected' as const,
  };
  const view: TodayView = {
    ...TODAY_VIEW_FIXTURE,
    agenda: {
      ...TODAY_VIEW_FIXTURE.agenda,
      appointments: [...TODAY_VIEW_FIXTURE.agenda.appointments, expectedInWindow],
    },
  };
  await open(page, '/hoje', { width: 390, height: 844 });
  await page.route('**/api/today', (route) => route.fulfill({ json: view }));
  await page.reload();

  const rowOf = (name: string) =>
    page
      .locator('#today-next-title')
      .locator('xpath=ancestor::section')
      .getByRole('listitem')
      .filter({ hasText: name });
  const inService = rowOf('Duarte Nuno Figueiredo');
  const arrived = rowOf('Helena Sofia Magalhães');
  const expected = rowOf('Marta Esperada Silva');

  await expect(inService).toContainText('Em atendimento');
  await expect(inService).not.toContainText('Hora prevista em curso');
  await expect(inService).not.toContainText('Na receção · Chegou');
  await expect(arrived).toContainText('Na receção · Chegou');
  await expect(arrived).not.toContainText('Hora prevista em curso');
  await expect(arrived).not.toContainText('Em atendimento');
  await expect(expected).toContainText('Hora prevista em curso');
});

// ---------------------------------------------------------------- UX-03 / UX-04: POS

function posArticles(): { articles: Article[]; families: ArticleFamily[] } {
  const names = [
    'Ortopedia e Reabilitação',
    'Dermocosmética',
    'Suplementos Nutricionais',
    'Material de Eletroterapia',
    'Acessórios de Treino',
    'Higiene e Cuidado',
  ];
  const families: ArticleFamily[] = names.map((name, index) => ({
    id: `fam-${index}`,
    version: 1,
    name,
    parentId: null,
    sortOrder: index,
    active: true,
    fromXd: false,
  }));
  const articles: Article[] = Array.from({ length: 24 }, (_, index) => ({
    ...ARTICLES_FIXTURE[index % ARTICLES_FIXTURE.length],
    id: `art-pos-${index}`,
    code: `POS-${index}`,
    name: `Artigo de teste ${index + 1} com nome razoavelmente comprido`,
    price: 5 + index * 3.35,
    familyId: families[index % families.length].id,
  }));
  return { articles, families };
}

async function openPos(page: Page, size: { width: number; height: number }): Promise<void> {
  const { articles, families } = posArticles();
  await open(page, '/vendas', size);
  await page.route('**/api/articles', (route) => route.fulfill({ json: articles }));
  await page.route('**/api/articles/families', (route) => route.fulfill({ json: families }));
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'POS' })).toBeVisible();
  await expect(page.locator('.sales-tile').first()).toBeVisible();
}

const scrollToEnd = (page: Page) =>
  page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));

for (const size of [
  { width: 390, height: 844 },
  { width: 360, height: 800 },
]) {
  test(`UX-03 cesto móvel a ${size.width}px não cobre preços nem desloca o catálogo ao adicionar`, async ({
    page,
  }) => {
    await openPos(page, size);
    const bar = page.locator('.sales-mobile-bar');
    await expect(bar).toBeVisible();
    await expect(bar).toContainText('Cesto vazio');
    const barBefore = await boxOf(bar);

    interface TileSnapshot {
      index: number;
      price: Box;
      tile: Box;
    }
    const snapshot = async (): Promise<TileSnapshot[]> => {
      const tiles = page.locator('.sales-tile');
      const count = await tiles.count();
      const result: TileSnapshot[] = [];
      for (let index = 0; index < count; index++) {
        result.push({
          index,
          price: await boxOf(tiles.nth(index).locator('.sales-tile-price')),
          tile: await boxOf(tiles.nth(index)),
        });
      }
      return result;
    };

    // Top of the catalogue: this is the audit scenario (add the first article).
    await page.evaluate(() => window.scrollTo(0, 0));
    const before = await snapshot();
    // «Fully visible» means inside the viewport and above the bar that is already on screen.
    const visibleBefore = before.filter(
      (item) => item.price.top >= 0 && item.price.bottom <= barBefore.top + EPS,
    );
    expect(visibleBefore.length, 'há preços visíveis antes de adicionar').toBeGreaterThanOrEqual(2);

    await page.locator('.sales-tile').first().click();
    await expect(bar).toContainText('1 artigo');
    const barAfter = await boxOf(bar);
    expect(
      Math.abs(barAfter.top - barBefore.top),
      'a barra não muda de posição',
    ).toBeLessThanOrEqual(EPS);
    expect(
      Math.abs(barAfter.height - barBefore.height),
      'a barra não muda de altura',
    ).toBeLessThanOrEqual(EPS);

    const after = await snapshot();
    for (const item of visibleBefore) {
      const priceAfter = after[item.index].price;
      expect
        .soft(
          intersects(priceAfter, barAfter),
          `preço do artigo ${item.index + 1} coberto pela barra`,
        )
        .toBe(false);
      expect
        .soft(
          Math.abs(priceAfter.top - item.price.top),
          `artigo ${item.index + 1} deslocou-se ao adicionar`,
        )
        .toBeLessThanOrEqual(EPS);
    }

    // Every tile can be scrolled fully above the bar; checked at the end of the page.
    await scrollToEnd(page);
    const last = page.locator('.sales-tile').last();
    const lastBox = await boxOf(last);
    const barEnd = await boxOf(bar);
    expect(lastBox.bottom, 'último artigo acima da barra').toBeLessThanOrEqual(barEnd.top + EPS);
    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  });
}

test('UX-03 teclado: artigo focado com Tab fica acima da barra do cesto', async ({ page }) => {
  await openPos(page, { width: 390, height: 844 });
  const bar = page.locator('.sales-mobile-bar');
  const tiles = page.locator('.sales-tile');
  const count = await tiles.count();
  for (let index = 0; index < count; index++) {
    await tiles.nth(index).focus();
    const tile = await boxOf(tiles.nth(index));
    const barBox = await boxOf(bar);
    expect
      .soft(intersects(tile, barBox), `artigo ${index + 1} focado fica sob a barra`)
      .toBe(false);
  }
});

test('UX-03 num cesto grande a barra mantém a altura e os totais não a alargam', async ({
  page,
}) => {
  await openPos(page, { width: 360, height: 800 });
  const bar = page.locator('.sales-mobile-bar');
  const empty = await boxOf(bar);
  const tiles = page.locator('.sales-tile');
  // Every tile of the page four times: a two-digit quantity and a larger total.
  const count = await tiles.count();
  for (let round = 0; round < 4; round++) {
    for (let index = 0; index < count; index++) {
      await tiles.nth(index).click();
    }
  }
  await expect(bar).toContainText(`${count * 4} artigos`);
  const full = await boxOf(bar);
  expect(full.height, 'altura da barra com cesto grande').toBeLessThanOrEqual(empty.height + 24);
  expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  await scrollToEnd(page);
  const last = await boxOf(tiles.last());
  expect(last.bottom).toBeLessThanOrEqual((await boxOf(bar)).top + EPS);
});

test('UX-03 no desktop não há barra e adicionar não faz scroll', async ({ page }) => {
  await openPos(page, { width: 1440, height: 900 });
  await expect(page.locator('.sales-mobile-bar')).toBeHidden();
  const scrollBefore = await page.evaluate(() => window.scrollY);
  await page.locator('.sales-tile').first().click();
  await expect(page.locator('.sales-tile-qty').first()).toBeVisible();
  expect(await page.evaluate(() => window.scrollY)).toBe(scrollBefore);
});

test('UX-04 categorias com overflow mostram indicação nos extremos a 390px', async ({ page }) => {
  await openPos(page, { width: 390, height: 844 });
  const group = page.getByRole('group', { name: 'Famílias' });
  const wrap = group.locator('xpath=..');
  const overflows = await group.evaluate((el) => el.scrollWidth > el.clientWidth + 1);
  expect(overflows, 'a fila de famílias deve ultrapassar a largura').toBe(true);

  const cue = (pseudo: '::before' | '::after') =>
    wrap.evaluate((el, which) => getComputedStyle(el, which).opacity, pseudo);
  await expect.poll(() => cue('::after')).toBe('1');
  expect(await cue('::before')).toBe('0');

  await group.evaluate((el) => (el.scrollLeft = el.scrollWidth));
  await expect.poll(() => cue('::after')).toBe('0');
  expect(await cue('::before')).toBe('1');
});

// ---------------------------------------------------------------- UX-05: public header

async function expectNameNotTruncated(name: Locator, label: string): Promise<void> {
  await expect(name).toBeVisible();
  const { scrollWidth, clientWidth } = await name.evaluate((el) => ({
    scrollWidth: el.scrollWidth,
    clientWidth: el.clientWidth,
  }));
  expect(scrollWidth, `${label} truncado (${scrollWidth} > ${clientWidth})`).toBeLessThanOrEqual(
    clientWidth,
  );
}

for (const width of [768, 1023, 1024]) {
  test(`UX-05 cabeçalho da página de estabelecimento a ${width}px`, async ({ page }) => {
    await open(page, '/g/clinica-tejo', { width, height: 900 }, { role: 'anonymous' });
    const name = page
      .locator('gf-public-header .truncate')
      .filter({ hasText: 'Clínica Tejo · Lisboa' });
    await expectNameNotTruncated(name, 'nome do estabelecimento');
    const nav = page.getByRole('navigation', { name: 'Secções da página' });
    if (width >= 1024) await expect(nav).toBeVisible();
    else await expect(nav).toBeHidden();
    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  });

  test(`UX-05 cabeçalho de /lojas a ${width}px`, async ({ page }) => {
    await open(page, '/lojas', { width, height: 900 }, { role: 'anonymous' });
    const name = page.locator('header p.truncate').filter({ hasText: 'Clínica Tejo' });
    await expectNameNotTruncated(name, 'nome da empresa');
    const nav = page.getByRole('navigation', { name: 'Secções da página' });
    if (width >= 1024) await expect(nav).toBeVisible();
    else await expect(nav).toBeHidden();
    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  });
}

// ---------------------------------------------------------------- UX-06: store choice

test('UX-06 escolha de espaço com nome de 100 caracteres sem espaços cabe a 360px', async ({
  page,
}) => {
  const longName = 'X'.repeat(100);
  const home = {
    companyName: 'Clínica Tejo',
    zones: PUBLIC_STORES_FIXTURE.stores.map((store, index) => ({
      ...PUBLIC_HOME_FIXTURE,
      clinicName: index === 0 ? longName : store.name,
      slug: store.slug,
      coverImageUrl: null,
      bookingAvailable: store.bookingEnabled,
      hasOtherStores: true,
      news: [],
    })) as PublicHomePage[],
  };
  await open(page, '/lojas', { width: 360, height: 800 }, { role: 'anonymous' });
  await page.route('**/api/public/home', (route) => route.fulfill({ json: home }));
  await page.reload();

  const group = page.getByRole('group', { name: 'Filtrar por zona' });
  await expect(group).toBeVisible();
  const check = async (phase: string) => {
    const container = await boxOf(group);
    const buttons = group.getByRole('button');
    const total = await buttons.count();
    expect(total).toBeGreaterThan(2);
    for (let index = 0; index < total; index++) {
      const box = await boxOf(buttons.nth(index));
      expect
        .soft(box.left, `${phase}: botão ${index} à esquerda`)
        .toBeGreaterThanOrEqual(container.left - EPS);
      expect
        .soft(box.right, `${phase}: botão ${index} à direita`)
        .toBeLessThanOrEqual(container.right + EPS);
      expect
        .soft(box.height, `${phase}: botão ${index} altura`)
        .toBeGreaterThanOrEqual(MIN_TARGET - EPS);
    }
    expect(await horizontalOverflow(page), `${phase}: overflow da página`).toBeLessThanOrEqual(0);
  };
  await check('não selecionado');
  await group.getByRole('button', { name: longName }).click();
  await expect(group.getByRole('button', { name: longName })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  await check('selecionado');
});

// ---------------------------------------------------------------- UX-07: patient contacts

for (const size of [
  { width: 390, height: 844 },
  { width: 1440, height: 900 },
]) {
  test(`UX-07 telefone e email da ficha têm área de toque de 44px a ${size.width}px`, async ({
    page,
  }) => {
    const patient: Patient = {
      ...PATIENTS_FIXTURE[0],
      phone: '911',
      email:
        'beatriz.almeida.costa.com.um.endereco.muito.longo.sem.quebras@dominio-de-teste-extenso.exemplo.pt',
    };
    await open(page, '/pacientes/pat-1', size);
    await page.route('**/api/patients/pat-1', (route) => route.fulfill({ json: patient }));
    await page.reload();
    const panel = page.locator('.patient-contact-panel');
    await expect(panel).toBeVisible();
    for (const selector of ['a[href^="tel:"]', 'a[href^="mailto:"]']) {
      const link = panel.locator(selector);
      await expect(link).toHaveCount(1);
      const box = await boxOf(link);
      expect.soft(box.height, `${selector} altura`).toBeGreaterThanOrEqual(MIN_TARGET - EPS);
      expect.soft(box.width, `${selector} largura`).toBeGreaterThanOrEqual(MIN_TARGET - EPS);
      expect.soft(box.right, `${selector} fora do ecrã`).toBeLessThanOrEqual(size.width + EPS);
    }
    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  });
}

// ---------------------------------------------------------------- Accessibility (axe) at 390px

const PHONE = { width: 390, height: 844 };

test.describe('acessibilidade axe a 390px', () => {
  test('POS vazio e com artigos', async ({ page }) => {
    await openPos(page, PHONE);
    expect(await runAxeAudit(page), 'POS vazio').toEqual([]);
    await page.locator('.sales-tile').first().click();
    await expect(page.locator('.sales-mobile-bar')).toContainText('1 artigo');
    expect(await runAxeAudit(page), 'POS com artigos').toEqual([]);
  });

  test('Hoje', async ({ page }) => {
    await open(page, '/hoje', PHONE);
    await expect(page.getByText('Na receção · Chegou')).toBeVisible();
    expect(await runAxeAudit(page)).toEqual([]);
  });

  test('marcação online com dias e próxima vaga', async ({ page }) => {
    await openBookingDays(page, PHONE);
    expect(await runAxeAudit(page)).toEqual([]);
  });

  test('escolha de estabelecimento', async ({ page }) => {
    await open(page, '/lojas', PHONE, { role: 'anonymous' });
    await expect(page.getByRole('group', { name: 'Filtrar por zona' })).toBeVisible();
    expect(await runAxeAudit(page)).toEqual([]);
  });

  test('ficha de cliente', async ({ page }) => {
    await open(page, '/pacientes/pat-1', PHONE);
    await expect(page.locator('.patient-contact-panel')).toBeVisible();
    expect(await runAxeAudit(page)).toEqual([]);
  });
});

// ---------------------------------------------------------------- Review screenshots (opt-in)

const SHOTS_DIR = '../.local/ux-r5-shots';

test.describe('capturas 390px para revisão (GF_UX_SHOTS=1)', () => {
  test.skip(!process.env['GF_UX_SHOTS'], 'só com GF_UX_SHOTS=1');
  test.beforeAll(() => mkdirSync(SHOTS_DIR, { recursive: true }));

  test('POS', async ({ page }) => {
    await openPos(page, PHONE);
    await page.screenshot({ path: `${SHOTS_DIR}/pos-vazio-390.png` });
    await page.locator('.sales-tile').first().click();
    await page.screenshot({ path: `${SHOTS_DIR}/pos-apos-adicionar-390.png` });
    await scrollToEnd(page);
    await page.screenshot({ path: `${SHOTS_DIR}/pos-fim-390.png` });
  });

  test('marcação online', async ({ page }) => {
    await openBookingDays(page, PHONE);
    await page.screenshot({ path: `${SHOTS_DIR}/marcacao-dias-390.png` });
  });

  test('Hoje', async ({ page }) => {
    await open(page, '/hoje', PHONE);
    await expect(page.getByText('Na receção · Chegou')).toBeVisible();
    await page.screenshot({ path: `${SHOTS_DIR}/hoje-390.png`, fullPage: true });
  });

  test('ficha de cliente', async ({ page }) => {
    await open(page, '/pacientes/pat-1', PHONE);
    await expect(page.locator('.patient-contact-panel')).toBeVisible();
    await page
      .locator('.patient-contact-panel')
      .screenshot({ path: `${SHOTS_DIR}/ficha-contactos-390.png` });
  });
});
