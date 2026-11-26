import { test, expect, Page } from '@playwright/test';
import { mkdirSync, writeFileSync } from 'node:fs';
import { installMockApi } from './visual/mock-api';

// Phone-width audit of every route (docs/UI-GUIDELINES.md §7 and §8), with its own rows and long names:
// an empty screen would hide most of these defects.
const routes = [
  'hoje',
  'maquinas-hoje',
  'agenda',
  'pacientes',
  'paciente',
  'caixa',
  'relatorios',
  'comunicacoes',
  'marcacao-online',
  'configuracao',
  'horarios',
  'meu-gabinete',
  'minhas-comunicacoes',
  'modulos',
  'agenda-inteligente',
  'conta',
  // Leader only: outside multi-tenant mode these redirect and the audit just repeats the agenda.
  'equipa',
  'funcionarios',
  'gabinetes',
  'equipamentos',
];
const viewports = [
  { width: 390, height: 844 },
  { width: 360, height: 800 },
  { width: 844, height: 390 },
  { width: 768, height: 1024 },
  { width: 1024, height: 768 },
];
const minTarget = 40;

interface Finding {
  kind: 'page-overflow' | 'clipped' | 'small-target' | 'zooming-field';
  element: string;
  size?: string;
}

async function audit(page: Page): Promise<Finding[]> {
  return page.evaluate((minimum) => {
    const findings: Finding[] = [];
    const viewport = document.documentElement.clientWidth;
    const describe = (element: Element) => {
      const text = (element.getAttribute('aria-label') || element.textContent || '')
        .trim()
        .replace(/\s+/g, ' ')
        .slice(0, 30);
      const classes = String(element.getAttribute('class') ?? '')
        .split(/\s+/)
        .filter((name) => name && !name.startsWith('ng-'))
        .slice(0, 2)
        .join('.');
      return `${element.tagName.toLowerCase()}${classes ? '.' + classes : ''} "${text}"`;
    };
    const visible = (element: Element) => {
      const style = getComputedStyle(element);
      const box = element.getBoundingClientRect();
      return (
        style.visibility !== 'hidden' && style.display !== 'none' && box.width > 1 && box.height > 1
      );
    };
    const insideScroller = (element: Element) => {
      for (let parent = element.parentElement; parent; parent = parent.parentElement) {
        if (['auto', 'scroll'].includes(getComputedStyle(parent).overflowX)) return true;
      }
      return false;
    };

    if (document.documentElement.scrollWidth > window.innerWidth) {
      findings.push({
        kind: 'page-overflow',
        element: `${document.documentElement.scrollWidth}px em ${window.innerWidth}px`,
      });
    }
    for (const element of Array.from(document.querySelectorAll('body *'))) {
      if (!visible(element) || element.closest('.sidebar, svg, [aria-hidden="true"]')) continue;
      if (element.getBoundingClientRect().right > viewport + 1 && !insideScroller(element)) {
        findings.push({ kind: 'clipped', element: describe(element) });
      }
    }
    const targets = document.querySelectorAll(
      'button, select, textarea, input:not([type="hidden"]), [role="button"], [role="tab"], a[gfButton]',
    );
    for (const element of Array.from(targets)) {
      if (!visible(element) || element.closest('.sidebar')) continue;
      // A checkbox's real target is its label.
      const target = element.closest('label') ?? element;
      const box = target.getBoundingClientRect();
      if (box.height < minimum - 0.5 || box.width < minimum - 0.5) {
        findings.push({
          kind: 'small-target',
          element: describe(element),
          size: `${Math.round(box.width)}x${Math.round(box.height)}`,
        });
      }
    }
    // Below 16px iOS zooms the page when the field gets focus.
    const fields = document.querySelectorAll(
      'select, textarea, input:not([type="hidden"]):not([type="checkbox"]):not([type="radio"])',
    );
    for (const element of Array.from(fields)) {
      if (!visible(element) || element.closest('.sidebar')) continue;
      const size = parseFloat(getComputedStyle(element).fontSize);
      if (size < 16) {
        findings.push({ kind: 'zooming-field', element: describe(element), size: `${size}px` });
      }
    }
    return findings;
  }, minTarget);
}

// A leader has to go through the team; a single clinic has no team and creates the profile directly.
async function createPractitioner(
  page: Page,
  create: (url: string, data: object) => Promise<{ id: string }>,
  name: string,
  suffix: string,
) {
  const me = await (await page.request.get('/api/auth/me')).json();
  if (me.organizationRole !== 'Leader') return create('/api/practitioners', { name });
  await create('/api/team/members', {
    name,
    username: `funcionario.${suffix}`,
    password: `Gf!${suffix}aZ`,
    establishmentId: me.clinicId,
    transferBufferMinutes: 0,
  });
  const listed = await (await page.request.get('/api/practitioners')).json();
  const people: { id: string; name: string }[] = listed.items ?? listed;
  return people.find((person) => person.name === name)!;
}

async function seed(page: Page) {
  const csrf = (await (await page.request.get('/api/auth/csrf')).json()).token;
  const headers = { 'X-CSRF-TOKEN': csrf };
  const suffix = Date.now().toString();
  const create = async (url: string, data: object, extra = {}) => {
    const response = await page.request.post(url, { headers: { ...headers, ...extra }, data });
    expect(response.status(), url).toBe(201);
    return (await response.json()) as { id: string };
  };
  const service = await create('/api/services', {
    name: `Tratamento prolongado de reabilitação funcional ${suffix}`,
    durationMinutes: 30,
    price: 1234.5,
  });
  const practitioner = await createPractitioner(
    page,
    create,
    `Profissional com nome bastante comprido ${suffix}`,
    suffix,
  );
  const day = new Date();
  for (let index = 0; index < 8; index++) {
    const patient = await create('/api/patients', {
      name: `Maria da Conceição Albuquerque e Vasconcelos ${index} ${suffix}`,
      phone: `9198765${10 + index}`,
    });
    day.setUTCHours(9 + index, 0, 0, 0);
    await create(
      '/api/appointments',
      {
        patientId: patient.id,
        serviceId: service.id,
        practitionerId: practitioner.id,
        startsAt: day.toISOString(),
      },
      { 'Idempotency-Key': crypto.randomUUID() },
    );
  }
}

async function open(page: Page, route: string) {
  if (route === 'paciente') {
    await page.goto('/pacientes');
    const first = page.locator('a[href^="/pacientes/"]').first();
    await expect(first).toBeVisible();
    await first.click();
    await expect(page).toHaveURL(/\/pacientes\/[^/]+$/);
    await expect(page.getByText('A carregar ficha')).toHaveCount(0);
  } else {
    await page.goto('/' + route);
  }
  await page.waitForLoadState('networkidle');
}

test('todas as rotas cabem no telemóvel e têm alvos de toque suficientes', async ({ page }) => {
  test.setTimeout(480000);
  const dir = process.env['GF_RESPONSIVE_DIR'];
  if (dir) mkdirSync(dir, { recursive: true });
  await page.setViewportSize(viewports[0]);
  await page.goto('/entrar');
  await page.getByLabel('Utilizador', { exact: true }).fill(process.env['GF_E2E_USER']!);
  await page.getByLabel('Palavra-passe', { exact: true }).fill(process.env['GF_E2E_PASSWORD']!);
  await page.getByRole('button', { name: 'Entrar no gabinete' }).click();
  await expect(page).toHaveURL(/\/hoje$/);

  await seed(page);

  const report: Record<string, Finding[]> = {};
  for (const route of routes) {
    for (const viewport of viewports) {
      const size = `${viewport.width}x${viewport.height}`;
      await page.setViewportSize(viewport);
      await open(page, route);
      const findings = await audit(page);
      if (findings.length) report[`${route}@${size}`] = findings;
      if (dir) await page.screenshot({ path: `${dir}/${route}-${size}.png`, fullPage: true });
    }
  }
  const dialogs = [
    { name: 'novo-paciente', route: 'pacientes', button: 'Novo paciente' },
    { name: 'nova-marcacao', route: 'agenda', button: 'Nova marcação' },
  ];
  for (const { name, route, button } of dialogs) {
    for (const viewport of viewports) {
      const size = `${viewport.width}x${viewport.height}`;
      await page.setViewportSize(viewport);
      await open(page, route);
      await page.getByRole('button', { name: button, exact: true }).click();
      await expect(page.getByRole('dialog')).toBeVisible();
      const findings = await audit(page);
      if (findings.length) report[`${name}@${size}`] = findings;
      if (dir) await page.screenshot({ path: `${dir}/${name}-${size}.png` });
    }
  }
  if (dir) writeFileSync(`${dir}/report.json`, JSON.stringify(report, null, 2));
  expect(report).toEqual({});
});

test('página pública /g/:slug cabe no telemóvel, preserva âncoras e cumpre alvos mínimos', async ({
  page,
}) => {
  const cases = [
    { name: 'loaded', route: '/g/clinica-tejo', state: 'loaded' as const },
    { name: 'sparse', route: '/g/clinica-tejo', state: 'empty' as const },
    { name: 'not-found', route: '/g/inexistente', state: 'loaded' as const },
    { name: 'error', route: '/g/clinica-tejo', state: 'error' as const },
    { name: 'lojas', route: '/lojas', state: 'loaded' as const },
    { name: 'lojas-vazio', route: '/lojas', state: 'empty' as const },
    { name: 'lojas-erro', route: '/lojas', state: 'error' as const },
  ];
  const report: Record<string, Finding[]> = {};
  for (const item of cases) {
    const api = await installMockApi(page, { role: 'anonymous', state: item.state });
    for (const viewport of viewports) {
      await page.setViewportSize(viewport);
      await page.goto(item.route);
      await page.waitForLoadState('networkidle');
      const findings = await audit(page);
      if (findings.length) report[`${item.name}@${viewport.width}x${viewport.height}`] = findings;
    }
    if (item.name === 'loaded') {
      await page.setViewportSize({ width: 1024, height: 768 });
      await page.goto('/g/clinica-tejo');
      await page.getByRole('link', { name: 'Serviços', exact: true }).click();
      await expect(page).toHaveURL(/\/g\/clinica-tejo#servicos$/);
    }
    api.assertClean();
    await page.unrouteAll({ behavior: 'ignoreErrors' });
  }
  expect(report).toEqual({});
});
