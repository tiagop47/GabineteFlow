import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, type Page, type Route } from '@playwright/test';

const SYNTHETIC_COVER_PNG = readFileSync(join(__dirname, 'synthetic-cover.png'));
import type { User } from '../../src/app/core/models';
import {
  ACTIVITY_REPORT_FIXTURE,
  AGENDA_PROFILES_FIXTURE,
  APPOINTMENT_DETAILS_FIXTURE,
  APPOINTMENTS_FIXTURE,
  ARTICLE_FAMILIES_FIXTURE,
  ARTICLES_FIXTURE,
  AVAILABILITY_FIXTURE,
  BLIND_CASH_CLOSE_FIXTURE,
  BRANDING_FIXTURE,
  CASH_OPENING_FIXTURE,
  CASH_RECONCILIATION_FIXTURE,
  CASH_SUMMARY_EMPTY_FIXTURE,
  CASH_SUMMARY_FIXTURE,
  CATALOG_TYPES_FIXTURE,
  CLINICAL_RECORDS_FIXTURE,
  COMMUNICATIONS_HEALTH_FIXTURE,
  CREATED_ESTABLISHMENTS_FIXTURE,
  EQUIPMENT_FIXTURE,
  ESTABLISHMENT_CHOICES,
  FIXED_NOW,
  LEADER_USER,
  LOCKED_ACCOUNT_FIXTURE,
  MODULES_FIXTURE,
  ONLINE_BOOKING_PROFILE_FIXTURE,
  ONLINE_BOOKING_READINESS_FIXTURE,
  ONLINE_BOOKING_SETTINGS_FIXTURE,
  ONLINE_PENDING_REQUESTS_FIXTURE,
  pagedResult,
  PATIENT_HISTORY_FIXTURE,
  PATIENTS_FIXTURE,
  PORTAL_REQUESTS_FIXTURE,
  PRACTITIONER_USER,
  PRACTITIONERS_FIXTURE,
  PUBLIC_BOOKING_PAGE_FIXTURE,
  PUBLIC_HOME_FIXTURE,
  PUBLIC_HOME_SPARSE_FIXTURE,
  PUBLIC_SLOTS_FIXTURE,
  PUBLIC_STORES_FIXTURE,
  RECEPTION_USER,
  SALES_FIXTURE,
  SERVICES_FIXTURE,
  SYNTHETIC_PRACTITIONER_SVG,
  TEAM_AGENDA_FIXTURE,
  TEAM_MEMBERS_FIXTURE,
  TODAY_EMPTY_FIXTURE,
  TODAY_VIEW_FIXTURE,
  WORKSPACE_FIXTURE,
  XD_CAPABILITIES_FIXTURE,
  XD_CONTACT_ISSUES_FIXTURE,
} from './fixtures';

export type VisualRole = 'leader' | 'reception' | 'practitioner' | 'anonymous';
export type VisualState = 'loaded' | 'empty' | 'error' | 'loading';

export interface MockApiOptions {
  role?: VisualRole;
  state?: VisualState;
  lockedAccount?: boolean;
  mustChangePassword?: boolean;
  staffProfileRequired?: boolean;
  portalSession?: boolean;
  /** Override specific paths to stay pending in 'loading' state (defaults to all data endpoints). */
  loadingPaths?: (string | RegExp)[];
  /** Override specific paths to return HTTP 500 in 'error' state (defaults to all data endpoints). */
  errorPaths?: (string | RegExp)[];
  /** Return malformed public data to trigger the unexpected-error fallback on public pages. */
  crashPublic?: boolean;
}

export interface MockApiController {
  readonly unmockedRequests: string[];
  releasePending(): Promise<void>;
  assertClean(): void;
}

const DEFAULT_DATA_ENDPOINTS: (string | RegExp)[] = [
  '/api/today',
  '/api/agenda/team',
  '/api/appointments',
  '/api/patients/page',
  /^\/api\/patients\/[^/]+$/,
  /^\/api\/patients\/[^/]+\/appointments$/,
  /^\/api\/patients\/[^/]+\/clinical-records$/,
  /^\/api\/session-packs\/patients\/[^/]+$/,
  '/api/documents/signing-requests',
  '/api/cash-register/summary',
  '/api/cash-register/reconciliation',
  '/api/articles',
  '/api/articles/families',
  /^\/api\/reports\/blind-close\/.+$/,
  '/api/reports/activity',
  '/api/workspace',
  '/api/catalog-types',
  '/api/equipment',
  '/api/equipment/utilization',
  '/api/equipment/board',
  '/api/services/page',
  '/api/practitioners/page',
  '/api/team/members',
  '/api/practitioners',
  /^\/api\/practitioners\/[^/]+\/availability$/,
  '/api/modules',
  '/api/online-booking/profile',
  '/api/public/home',
  '/api/public/stores',
  /^\/api\/public\/booking\/[^/]+$/,
  /^\/api\/public\/booking\/[^/]+\/home$/,
  /^\/api\/public\/booking\/[^/]+\/privacy$/,
  /^\/api\/public\/booking\/[^/]+\/slots$/,
];

const EQUIPMENT_UTILIZATION_RANGES: Record<string, { fromDate: string; toDate: string }> = {
  '7d': { fromDate: '2026-11-16', toDate: '2026-11-22' },
  '30d': { fromDate: '2026-10-24', toDate: '2026-11-22' },
  month: { fromDate: '2026-11-01', toDate: '2026-11-30' },
};

const EQUIPMENT_UTILIZATION_FIXTURE = {
  period: '30d',
  fromDate: '2026-10-24',
  toDate: '2026-11-22',
  timeZone: 'Europe/Lisbon',
  items: [
    {
      id: 'eq-laser',
      name: 'Laser Terapêutico L1',
      active: true,
      inMaintenance: false,
      published: true,
      publicDescription: null,
      version: 1,
      completedSessions: 12,
      scheduledSessions: 18,
      bookedHours: 9.5,
      availableHours: 80,
      utilizationPercent: 11.9,
      nextAppointmentStartsAtUtc: '2026-11-23T09:30:00.000Z',
      futureScheduledCount: 3,
    },
    {
      id: 'eq-ondas',
      name: 'Ondas de Choque OC2',
      active: false,
      inMaintenance: false,
      published: false,
      publicDescription: null,
      version: 2,
      completedSessions: 0,
      scheduledSessions: 0,
      bookedHours: 0,
      availableHours: 0,
      utilizationPercent: null,
      nextAppointmentStartsAtUtc: null,
      futureScheduledCount: 0,
    },
  ],
};

function matchesAny(path: string, patterns: (string | RegExp)[]): boolean {
  return patterns.some((pattern) =>
    typeof pattern === 'string' ? path === pattern : pattern.test(path),
  );
}

function resolveUser(options: MockApiOptions): User | null {
  const role = options.role ?? 'leader';
  if (role === 'anonymous') return null;
  const base =
    role === 'reception'
      ? RECEPTION_USER
      : role === 'practitioner'
        ? PRACTITIONER_USER
        : LEADER_USER;
  return {
    ...base,
    ...(options.mustChangePassword ? { mustChangePassword: true } : {}),
    ...(options.staffProfileRequired ? { staffProfileRequired: true, practitionerId: null } : {}),
  };
}

export async function installMockApi(
  page: Page,
  options: MockApiOptions = {},
): Promise<MockApiController> {
  const state: VisualState = options.state ?? 'loaded';
  const user = resolveUser(options);
  const unmockedRequests: string[] = [];
  const pendingResolvers: (() => void)[] = [];

  await page.clock.setFixedTime(new Date(FIXED_NOW));

  await page.addInitScript(
    (init: { locked: typeof LOCKED_ACCOUNT_FIXTURE | null }) => {
      try {
        localStorage.setItem('gf.installApp.dismissed', '1');
        if (init.locked) {
          sessionStorage.setItem('gabineteflow.screen-lock', JSON.stringify(init.locked));
        } else {
          sessionStorage.removeItem('gabineteflow.screen-lock');
        }
      } catch {
        // Storage unavailable.
      }
    },
    { locked: options.lockedAccount ? LOCKED_ACCOUNT_FIXTURE : null },
  );

  const loadingPatterns = options.loadingPaths ?? DEFAULT_DATA_ENDPOINTS;
  const errorPatterns = options.errorPaths ?? DEFAULT_DATA_ENDPOINTS;

  const holdPending = (route: Route) =>
    new Promise<void>((resolve) => {
      pendingResolvers.push(() => {
        void route.abort('aborted').catch(() => undefined);
        resolve();
      });
    });

  const fail500 = (route: Route, message = 'Ocorreu um erro interno no servidor (HTTP 500).') =>
    route.fulfill({
      status: 500,
      contentType: 'application/json',
      body: JSON.stringify({ code: 'InternalServerError', message }),
    });

  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const method = request.method();
    const url = new URL(request.url());
    const path = url.pathname;

    // 1. Always-resolved discovery / shell endpoints (unless explicitly targeted in loadingPaths/errorPaths)
    if (method === 'GET' && path === '/api/public/branding') {
      await route.fulfill({ json: BRANDING_FIXTURE });
      return;
    }
    if (method === 'GET' && path === '/api/auth/csrf') {
      await route.fulfill({ json: { token: 'csrf-visual-token' } });
      return;
    }
    if (method === 'GET' && path === '/api/auth/me') {
      if (!user) {
        await route.fulfill({ status: 401, json: { code: 'Unauthorized' } });
      } else {
        await route.fulfill({ json: user });
      }
      return;
    }
    if (method === 'POST' && path === '/api/auth/logout') {
      await route.fulfill({ status: 204, body: '' });
      return;
    }
    if (method === 'GET' && path === '/api/communications/health') {
      await route.fulfill({ json: COMMUNICATIONS_HEALTH_FIXTURE });
      return;
    }

    // 2. Check if this endpoint is configured to stay pending ('loading') or fail ('error')
    if (state === 'loading' && method === 'GET' && matchesAny(path, loadingPatterns)) {
      await holdPending(route);
      return;
    }
    if (state === 'loading' && method === 'POST' && matchesAny(path, loadingPatterns)) {
      await holdPending(route);
      return;
    }
    if (state === 'error' && matchesAny(path, errorPatterns)) {
      await fail500(route);
      return;
    }

    // 3. Auth mutations & establishment choices
    if (method === 'POST' && path === '/api/auth/login') {
      await route.fulfill({ json: { ok: true } });
      return;
    }
    if (method === 'POST' && path === '/api/auth/change-password') {
      await route.fulfill({ json: { ok: true } });
      return;
    }
    if (method === 'GET' && path === '/api/auth/establishments') {
      await route.fulfill({
        json: state === 'empty' ? [] : ESTABLISHMENT_CHOICES,
      });
      return;
    }

    // 4. Today (/hoje)
    if (method === 'GET' && path === '/api/today') {
      // Expiring packs are only sent to profiles with patient access.
      const todayView =
        options.role === 'practitioner'
          ? { ...TODAY_VIEW_FIXTURE, expiringPacks: null }
          : TODAY_VIEW_FIXTURE;
      await route.fulfill({
        json: state === 'empty' ? TODAY_EMPTY_FIXTURE : todayView,
      });
      return;
    }

    // 5. Agenda (/agenda)
    if (method === 'GET' && path === '/api/agenda/team') {
      await route.fulfill({
        json:
          state === 'empty'
            ? { resources: PRACTITIONERS_FIXTURE, appointments: [] }
            : TEAM_AGENDA_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/appointments') {
      const own = APPOINTMENTS_FIXTURE.filter(
        (a) => !user?.practitionerId || a.practitionerId === user.practitionerId,
      );
      await route.fulfill({ json: state === 'empty' ? [] : own });
      return;
    }
    if (method === 'GET' && path === '/api/appointments/patient-options') {
      await route.fulfill({ json: state === 'empty' ? [] : PATIENTS_FIXTURE });
      return;
    }
    if (method === 'POST' && path === '/api/appointments') {
      await route.fulfill({
        status: 201,
        json: { ...APPOINTMENTS_FIXTURE[0], id: 'apt-new', version: 1 },
      });
      return;
    }
    if (method === 'POST' && /^\/api\/appointments\/[^/]+\/arrival$/.test(path)) {
      const id = path.split('/')[3];
      const found = APPOINTMENTS_FIXTURE.find((a) => a.id === id) ?? APPOINTMENTS_FIXTURE[0];
      await route.fulfill({
        json: { ...found, attendance: 'Arrived', version: found.version + 1 },
      });
      return;
    }
    if (method === 'GET' && /^\/api\/appointments\/[^/]+\/pre-intake$/.test(path)) {
      await route.fulfill({ status: 204 });
      return;
    }
    if (method === 'GET' && /^\/api\/appointments\/[^/]+$/.test(path)) {
      await route.fulfill({ json: APPOINTMENT_DETAILS_FIXTURE });
      return;
    }
    if (method === 'GET' && path === '/api/online-booking/requests') {
      await route.fulfill({
        json: state === 'loaded' ? ONLINE_PENDING_REQUESTS_FIXTURE : [],
      });
      return;
    }
    if (method === 'POST' && /^\/api\/online-booking\/requests\/[^/]+\/approve$/.test(path)) {
      await route.fulfill({
        json: { ...APPOINTMENTS_FIXTURE[0], id: 'apt-approved', version: 1 },
      });
      return;
    }

    // 6. Patients (/pacientes & /pacientes/:id)
    if (method === 'GET' && path === '/api/patients/page') {
      await route.fulfill({
        json: pagedResult(state === 'empty' ? [] : PATIENTS_FIXTURE),
      });
      return;
    }
    if (method === 'GET' && path === '/api/patients') {
      await route.fulfill({ json: state === 'empty' ? [] : PATIENTS_FIXTURE });
      return;
    }
    if (method === 'GET' && /^\/api\/patients\/[^/]+$/.test(path)) {
      const id = path.split('/').pop()!;
      const found = PATIENTS_FIXTURE.find((p) => p.id === id) ?? PATIENTS_FIXTURE[0];
      await route.fulfill({ json: found });
      return;
    }
    if (method === 'GET' && /^\/api\/patients\/[^/]+\/appointments$/.test(path)) {
      await route.fulfill({
        json: state === 'empty' ? pagedResult([], 20) : PATIENT_HISTORY_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/patients\/[^/]+\/clinical-records$/.test(path)) {
      await route.fulfill({
        json: state === 'empty' ? [] : CLINICAL_RECORDS_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/patients\/[^/]+\/communication-preferences$/.test(path)) {
      await route.fulfill({
        json: {
          transactionalSmsAllowed: true,
          transactionalEmailAllowed: true,
          promotionalSmsConsent: false,
          promotionalEmailConsent: false,
          birthdaySmsAllowed: true,
          updatedAt: FIXED_NOW,
          updatedBy: LEADER_USER.name,
          version: 1,
        },
      });
      return;
    }
    if (method === 'GET' && /^\/api\/sales\/by-patient\/[^/]+$/.test(path)) {
      await route.fulfill({ json: state === 'empty' ? [] : SALES_FIXTURE });
      return;
    }
    if (method === 'GET' && /^\/api\/session-packs\/patients\/[^/]+$/.test(path)) {
      await route.fulfill({ json: [] });
      return;
    }
    if (method === 'GET' && path === '/api/session-packs/templates') {
      await route.fulfill({ json: [] });
      return;
    }
    if (method === 'GET' && path === '/api/documents/signing-requests') {
      await route.fulfill({ json: [] });
      return;
    }
    if (method === 'GET' && path === '/api/integrations/xd/capabilities') {
      await route.fulfill({ json: XD_CAPABILITIES_FIXTURE });
      return;
    }
    if (method === 'GET' && path === '/api/integrations/xd/contact-issues') {
      await route.fulfill({
        json: state === 'loaded' ? XD_CONTACT_ISSUES_FIXTURE : [],
      });
      return;
    }

    // 7. Cash register (/caixa)
    if (method === 'GET' && path === '/api/cash-register/opening') {
      await route.fulfill({ json: CASH_OPENING_FIXTURE });
      return;
    }
    if (method === 'GET' && path === '/api/cash-register/summary') {
      await route.fulfill({
        json: state === 'empty' ? CASH_SUMMARY_EMPTY_FIXTURE : CASH_SUMMARY_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/cash-register/reconciliation') {
      await route.fulfill({ json: CASH_RECONCILIATION_FIXTURE });
      return;
    }

    // 8. Sales / POS (/vendas) & Articles (/artigos)
    if (method === 'GET' && path === '/api/articles/families') {
      await route.fulfill({
        json: state === 'empty' ? [] : ARTICLE_FAMILIES_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/articles') {
      await route.fulfill({
        json: state === 'empty' ? [] : ARTICLES_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/sales') {
      await route.fulfill({ json: state === 'empty' ? [] : SALES_FIXTURE });
      return;
    }

    // 9. Reports (/relatorios)
    if (method === 'GET' && /^\/api\/reports\/blind-close\/.+$/.test(path)) {
      await route.fulfill({
        json: state === 'empty' ? null : BLIND_CASH_CLOSE_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/reports/activity') {
      await route.fulfill({
        json:
          state === 'empty'
            ? {
                ...ACTIVITY_REPORT_FIXTURE,
                totalAppointments: 0,
                completedAppointments: 0,
                cancelledAppointments: 0,
                noShowAppointments: 0,
                totalExpectedRevenue: 0,
                totalCompletedRevenue: 0,
                attendanceRatePercent: 0,
                byPractitioner: [],
                byService: [],
              }
            : ACTIVITY_REPORT_FIXTURE,
      });
      return;
    }

    // 10. Settings (/configuracao) & Schedules (/horarios)
    if (method === 'GET' && path === '/api/workspace') {
      await route.fulfill({ json: WORKSPACE_FIXTURE });
      return;
    }
    if (method === 'GET' && path === '/api/catalog-types') {
      await route.fulfill({
        json: state === 'empty' ? [] : CATALOG_TYPES_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/equipment') {
      await route.fulfill({
        json: state === 'empty' ? [] : EQUIPMENT_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/equipment/board') {
      await route.fulfill({
        json: {
          ...EQUIPMENT_BOARD_FIXTURE,
          items: state === 'empty' ? [] : EQUIPMENT_BOARD_FIXTURE.items,
        },
      });
      return;
    }
    if (method === 'GET' && path === '/api/equipment/utilization') {
      const requested = url.searchParams.get('period') ?? '30d';
      const period = requested in EQUIPMENT_UTILIZATION_RANGES ? requested : '30d';
      const range = EQUIPMENT_UTILIZATION_RANGES[period];
      const base =
        state === 'empty'
          ? { ...EQUIPMENT_UTILIZATION_FIXTURE, items: [] }
          : EQUIPMENT_UTILIZATION_FIXTURE;
      await route.fulfill({
        json: { ...base, period, ...range },
      });
      return;
    }
    if (method === 'GET' && path === '/api/services/page') {
      await route.fulfill({
        json: pagedResult(state === 'empty' ? [] : SERVICES_FIXTURE),
      });
      return;
    }
    if (method === 'GET' && path === '/api/services') {
      await route.fulfill({
        json: state === 'empty' ? [] : SERVICES_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/practitioners/page') {
      await route.fulfill({
        json: pagedResult(state === 'empty' ? [] : PRACTITIONERS_FIXTURE),
      });
      return;
    }
    if (method === 'GET' && path === '/api/practitioners') {
      await route.fulfill({
        json: state === 'empty' ? [] : PRACTITIONERS_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/practitioners\/[^/]+\/availability$/.test(path)) {
      const id = path.split('/')[3];
      await route.fulfill({
        json:
          state === 'empty'
            ? { ...AVAILABILITY_FIXTURE, practitionerId: id, windows: [], closedDates: [] }
            : { ...AVAILABILITY_FIXTURE, practitionerId: id },
      });
      return;
    }

    // 11. Team (/equipa, /funcionarios, /gabinetes)
    if (method === 'POST' && path === '/api/team/members/self') {
      await route.fulfill({ json: TEAM_MEMBERS_FIXTURE[0] });
      return;
    }
    if (method === 'GET' && path === '/api/team/members') {
      await route.fulfill({
        json: pagedResult(state === 'empty' ? [] : TEAM_MEMBERS_FIXTURE, 20),
      });
      return;
    }
    if (method === 'GET' && path === '/api/organization/establishments') {
      await route.fulfill({
        json: state === 'empty' ? [] : CREATED_ESTABLISHMENTS_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/team\/establishments\/[^/]+\/agenda-profiles$/.test(path)) {
      await route.fulfill({
        json: state === 'empty' ? [] : AGENDA_PROFILES_FIXTURE,
      });
      return;
    }

    // 12. Modules (/modulos)
    if (method === 'GET' && path === '/api/modules') {
      await route.fulfill({
        json: state === 'empty' ? [] : MODULES_FIXTURE,
      });
      return;
    }

    // 13. Online booking settings & Public booking (/marcar/:slug, /g/:slug)
    if (method === 'GET' && path === '/api/online-booking/settings') {
      await route.fulfill({
        json: state === 'empty' ? null : ONLINE_BOOKING_SETTINGS_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/online-booking/profile') {
      await route.fulfill({
        json:
          state === 'empty'
            ? {
                tagline: null,
                about: null,
                addressLine: null,
                postalCode: null,
                city: null,
                phone: null,
                email: null,
                openingHours: null,
                highlights: [],
                showServices: true,
                showTeam: true,
                showEquipment: false,
                showContacts: true,
                version: 0,
              }
            : ONLINE_BOOKING_PROFILE_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && path === '/api/online-booking/readiness') {
      await route.fulfill({ json: ONLINE_BOOKING_READINESS_FIXTURE });
      return;
    }
    if (method === 'GET' && path === '/api/online-booking/news') {
      await route.fulfill({ json: [] });
      return;
    }
    if (method === 'GET' && path === '/api/online-booking/cover-photo') {
      await route.fulfill({ json: { pngBase64: null, version: 0 } });
      return;
    }
    if (method === 'GET' && /^\/api\/online-booking\/practitioners\/[^/]+\/photo$/.test(path)) {
      const practitionerId = decodeURIComponent(path.split('/')[4]);
      await route.fulfill({
        json: {
          practitionerId,
          pngBase64: null,
          published: practitionerId === 'prac-ana',
          version: 1,
        },
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+\/cover$/.test(path)) {
      await route.fulfill({
        status: 200,
        contentType: 'image/png',
        body: SYNTHETIC_COVER_PNG,
      });
      return;
    }
    if (
      method === 'GET' &&
      (/^\/api\/public\/booking\/[^/]+\/practitioners\/[^/]+\/photo$/.test(path) ||
        /^\/api\/public\/booking\/[^/]+\/images\/[^/]+$/.test(path))
    ) {
      await route.fulfill({
        status: 200,
        contentType: 'image/svg+xml',
        body: SYNTHETIC_PRACTITIONER_SVG,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+\/home$/.test(path)) {
      const slug = decodeURIComponent(path.split('/')[4]);
      if (slug === 'inexistente') {
        await route.fulfill({ status: 404, json: { code: 'NotFound' } });
        return;
      }
      if (options.crashPublic) {
        await route.fulfill({
          json: {
            ...PUBLIC_HOME_FIXTURE,
            services: null,
            team: null,
            equipment: null,
            highlights: null,
            contacts: null,
          },
        });
        return;
      }
      await route.fulfill({
        json: state === 'empty' ? PUBLIC_HOME_SPARSE_FIXTURE : PUBLIC_HOME_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+\/privacy$/.test(path)) {
      await route.fulfill({
        json: { privacyNotice: ONLINE_BOOKING_SETTINGS_FIXTURE.privacyNotice ?? null },
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+\/equipment-availability$/.test(path)) {
      await route.fulfill({
        json:
          state === 'empty'
            ? []
            : PUBLIC_HOME_FIXTURE.equipment.map((item) => ({
                equipmentId: item.id,
                name: item.name,
                imageUrl: item.imageUrl ?? null,
                inMaintenance: Boolean(item.inMaintenance),
                nextFreeStartsAtUtc: '2026-10-15T14:30:00Z',
                serviceId: PUBLIC_HOME_FIXTURE.services[0]?.id ?? null,
              })),
      });
      return;
    }
    if (method === 'GET' && path === '/api/public/home') {
      await route.fulfill({
        json:
          state === 'empty'
            ? { companyName: '', zones: [] }
            : {
                companyName: 'Clínica Tejo',
                zones: PUBLIC_STORES_FIXTURE.stores.map((store, index) => ({
                  ...PUBLIC_HOME_FIXTURE,
                  clinicName: store.name,
                  slug: store.slug,
                  coverImageUrl: store.coverImageUrl,
                  bookingAvailable: store.bookingEnabled,
                  hasOtherStores: true,
                  contacts: {
                    addressLine: store.addressLine,
                    postalCode: store.postalCode,
                    city: store.city,
                    phone: store.phone,
                    email: PUBLIC_HOME_FIXTURE.contacts?.email ?? null,
                    openingHours: PUBLIC_HOME_FIXTURE.contacts?.openingHours ?? null,
                  },
                  news: index === 0 ? PUBLIC_HOME_FIXTURE.news : [],
                })),
              },
      });
      return;
    }
    if (method === 'GET' && path === '/api/public/stores') {
      await route.fulfill({
        json: state === 'empty' ? { stores: [] } : PUBLIC_STORES_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+$/.test(path)) {
      const slug = decodeURIComponent(path.split('/')[4]);
      if (slug === 'inexistente') {
        await route.fulfill({ status: 404, json: { code: 'NotFound' } });
        return;
      }
      if (options.crashPublic) {
        await route.fulfill({
          json: {
            ...PUBLIC_BOOKING_PAGE_FIXTURE,
            services: null,
            practitioners: null,
          },
        });
        return;
      }
      await route.fulfill({
        json:
          state === 'empty'
            ? { ...PUBLIC_BOOKING_PAGE_FIXTURE, practitioners: [] }
            : PUBLIC_BOOKING_PAGE_FIXTURE,
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/booking\/[^/]+\/slots$/.test(path)) {
      const practitionerId = url.searchParams.get('practitionerId');
      await route.fulfill({
        json:
          state === 'empty'
            ? []
            : PUBLIC_SLOTS_FIXTURE.filter(
                (slot) => !practitionerId || slot.practitionerId === practitionerId,
              ),
      });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/patient-portal\/[^/]+\/packs$/.test(path)) {
      await route.fulfill({ json: [] });
      return;
    }
    if (method === 'GET' && /^\/api\/public\/patient-portal\/[^/]+\/equipment$/.test(path)) {
      await route.fulfill({
        headers: { 'Cache-Control': 'no-store' },
        json: { items: [], generatedAt: '2026-11-22T12:00:00Z' },
      });
      return;
    }
    if (method === 'GET' && options.portalSession) {
      if (path === '/api/patient-portal/session/clinica-tejo') {
        await route.fulfill({
          json: {
            token: 'visual-portal-token',
            contact: {
              name: 'Mariana Silva',
              phone: '+351912345678',
              email: 'mariana@exemplo.pt',
            },
          },
        });
        return;
      }
      if (path === '/api/patient-portal/session/clinica-tejo/requests') {
        await route.fulfill({ json: PORTAL_REQUESTS_FIXTURE });
        return;
      }
    }
    if (method === 'GET' && /^\/api\/patient-portal\/session\/[^/]+(?:\/requests)?$/.test(path)) {
      await route.fulfill({ status: 401, json: { code: 'Unauthorized' } });
      return;
    }

    // Unmocked API request -> record and fail!
    unmockedRequests.push(`${method} ${path}`);
    await route.fulfill({
      status: 599,
      contentType: 'application/json',
      body: JSON.stringify({ message: `Unmocked API call in visual test: ${method} ${path}` }),
    });
  });

  return {
    unmockedRequests,
    async releasePending() {
      while (pendingResolvers.length > 0) {
        const resolve = pendingResolvers.pop();
        resolve?.();
      }
    },
    assertClean() {
      expect(unmockedRequests, 'Chamadas /api/ não simuladas detetadas').toEqual([]);
    },
  };
}

// Machine board with one machine per state; long names exercise wrapping at phone width.
const EQUIPMENT_BOARD_FIXTURE = {
  date: '2026-04-20',
  timeZone: 'Europe/Lisbon',
  nowUtc: '2026-04-20T09:22:00Z',
  items: [
    {
      id: 'board-a',
      name: 'Solário vertical de alta pressão número um',
      imageUrl: null,
      active: true,
      inMaintenance: false,
      cleanupMinutes: 5,
      status: 'Cleaning',
      currentEndsAtUtc: null,
      busyUntilUtc: '2026-04-20T09:25:00Z',
      nextFreeStartsAtUtc: '2026-04-20T09:25:00Z',
      nextFreeServiceId: 'svc-solario',
      nextFreeServiceName: 'Solário 20 min',
      nextFreeDurationMinutes: 20,
      nextFreePractitionerId: 'p-1',
      sessions: [
        {
          appointmentId: 'board-ap-1',
          startsAtUtc: '2026-04-20T09:00:00Z',
          endsAtUtc: '2026-04-20T09:20:00Z',
          busyUntilUtc: '2026-04-20T09:25:00Z',
          patientName: 'Maria Fictícia de Albuquerque e Vasconcelos',
          serviceName: 'Solário 20 min',
          durationMinutes: 20,
          status: 'Scheduled',
        },
      ],
    },
    {
      id: 'board-b',
      name: 'Solário 2',
      imageUrl: null,
      active: true,
      inMaintenance: false,
      cleanupMinutes: 0,
      status: 'InSession',
      currentEndsAtUtc: '2026-04-20T09:30:00Z',
      busyUntilUtc: '2026-04-20T09:30:00Z',
      nextFreeStartsAtUtc: '2026-04-20T09:30:00Z',
      nextFreeServiceId: 'svc-solario',
      nextFreeServiceName: 'Solário 20 min',
      nextFreeDurationMinutes: 20,
      nextFreePractitionerId: 'p-1',
      sessions: [],
    },
    {
      id: 'board-c',
      name: 'Solário 3',
      imageUrl: null,
      active: true,
      inMaintenance: true,
      cleanupMinutes: 0,
      status: 'Maintenance',
      currentEndsAtUtc: null,
      busyUntilUtc: null,
      nextFreeStartsAtUtc: null,
      nextFreeServiceId: null,
      nextFreeServiceName: null,
      nextFreeDurationMinutes: null,
      nextFreePractitionerId: null,
      sessions: [],
    },
  ],
};
