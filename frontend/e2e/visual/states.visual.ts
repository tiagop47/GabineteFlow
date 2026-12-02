import { expect, test, type Page } from '@playwright/test';
import { mkdirSync, writeFileSync } from 'node:fs';
import {
  auditResponsiveLayout,
  EDGE_VIEWPORTS,
  VISUAL_VIEWPORTS,
  expectNoHorizontalOverflow,
  type ResponsiveFinding,
  runAxeAudit,
  stabilizePage,
} from './audit';
import { installMockApi, type MockApiOptions } from './mock-api';

interface StateScreenCase {
  id: string;
  route: string;
  options: MockApiOptions;
  viewports?: readonly { width: number; height: number }[];
  prepare?: (page: Page) => Promise<void>;
  ready: (page: Page) => Promise<void>;
  recover?: (page: Page) => Promise<void>;
}

const PUBLIC_STATE_VIEWPORTS = VISUAL_VIEWPORTS;

const STATE_CASES: StateScreenCase[] = [
  // 1. Hoje (/hoje)
  {
    id: 'hoje-vazio',
    route: '/hoje',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Sem marcações por vir')).toBeVisible();
    },
  },
  {
    id: 'hoje-erro',
    route: '/hoje',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'hoje-carga',
    route: '/hoje',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByText('A carregar o dia de hoje.')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 2. Agenda (/agenda)
  {
    id: 'agenda-vazio',
    route: '/agenda',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Sem marcações neste período')).toBeVisible();
    },
  },
  {
    id: 'agenda-erro',
    route: '/agenda',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'agenda-carga',
    route: '/agenda',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.locator('[data-agenda-skeleton]')).toBeVisible();
    },
  },

  // 3. Pacientes — Lista (/pacientes)
  {
    id: 'pacientes-lista-vazio',
    route: '/pacientes',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('A primeira ficha começa aqui.')).toBeVisible();
    },
  },
  {
    id: 'pacientes-lista-erro',
    route: '/pacientes',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'pacientes-lista-carga',
    route: '/pacientes',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByTestId('patients-skeleton')).toBeVisible();
    },
  },

  // 4. Pacientes — Ficha (/pacientes/pat-1)
  {
    id: 'pacientes-ficha-vazio',
    route: '/pacientes/pat-1',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Sem registos clínicos.')).toBeVisible();
    },
  },
  {
    id: 'pacientes-ficha-erro',
    route: '/pacientes/pat-1',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.locator('gf-alert')).toBeVisible();
    },
  },
  {
    id: 'pacientes-ficha-carga',
    route: '/pacientes/pat-1',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByTestId('patient-skeleton')).toBeVisible();
    },
  },

  // 5. Caixa (/caixa)
  {
    id: 'caixa-vazio',
    route: '/caixa',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Nenhum movimento de caixa neste dia')).toBeVisible();
    },
  },
  {
    id: 'caixa-erro',
    route: '/caixa',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'caixa-carga',
    route: '/caixa',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByText('A carregar movimentos de caixa.')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 6. Vendas / POS (/vendas)
  {
    id: 'vendas-vazio',
    route: '/vendas',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Ainda não há artigos para vender')).toBeVisible();
    },
  },
  {
    id: 'vendas-erro',
    route: '/vendas',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'vendas-carga',
    route: '/vendas',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByText('A carregar artigos.')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 7. Artigos (/artigos)
  {
    id: 'artigos-vazio',
    route: '/artigos',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Ainda não há famílias')).toBeVisible();
      await expect(page.getByText('Ainda não há artigos')).toBeVisible();
    },
  },
  {
    id: 'artigos-erro',
    route: '/artigos',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.locator('gf-alert')).toBeVisible();
    },
  },
  {
    id: 'artigos-carga',
    route: '/artigos',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByText('A carregar artigos.')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 8. Relatórios (/relatorios)
  {
    id: 'relatorios-vazio',
    route: '/relatorios',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { name: 'Conferência de fim de dia (contagem cega)' }),
      ).toBeVisible();
      await expect(
        page.getByRole('button', { name: 'Conferir e gerar relatório de fecho' }),
      ).toBeVisible();
    },
  },
  {
    id: 'relatorios-erro',
    route: '/relatorios',
    options: { state: 'error' },
    ready: async (page) => {
      const alert = page.getByRole('alert').filter({
        hasText: 'O serviço está temporariamente indisponível.',
      });
      await expect(alert).toBeVisible();
      await expect(alert.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
    recover: async (page) => {
      const date = await page.getByLabel('Data da caixa:').inputValue();
      await page.route(
        `**/api/reports/blind-close/${date}`,
        (route) => route.fulfill({ status: 204 }),
        { times: 1 },
      );
      await page.getByRole('button', { name: 'Tentar novamente' }).click();
      await expect(
        page.getByRole('button', { name: 'Conferir e gerar relatório de fecho' }),
      ).toBeVisible();
      await expect(
        page.getByRole('alert').filter({ hasText: 'O serviço está temporariamente indisponível.' }),
      ).toHaveCount(0);
    },
  },
  {
    id: 'relatorios-carga',
    route: '/relatorios',
    options: { state: 'loading', loadingPaths: ['/api/reports/activity'] },
    prepare: async (page) => {
      await page.getByRole('button', { name: /Produtividade e vendas/ }).click();
    },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'A calcular…' })).toBeVisible();
    },
  },

  // 9. Configuração (/configuracao)
  {
    id: 'configuracao-vazio',
    route: '/configuracao',
    options: { state: 'empty' },
    ready: async (page) => {
      const tabs = page.getByRole('tablist', { name: 'Secções da configuração' });
      await expect(page.getByRole('heading', { level: 1, name: 'Configuração' })).toBeVisible();
      await tabs.getByRole('tab', { name: 'Serviços' }).click();
      await expect(page.getByText('Ainda não existem serviços')).toBeVisible();
      await tabs.getByRole('tab', { name: 'Máquinas' }).click();
      await expect(page.getByText('Ainda não há máquinas')).toBeVisible();
      await tabs.getByRole('tab', { name: 'Gabinete' }).click();
      await expect(page.getByRole('heading', { name: 'Identifique o gabinete' })).toBeVisible();
      await tabs.getByRole('tab', { name: 'Tipos' }).click();
      await expect(page.getByText('Ainda não tem tipos de serviço criados.')).toBeVisible();
    },
  },
  {
    id: 'configuracao-erro',
    route: '/configuracao',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Atualizar gabinete' })).toBeVisible();
      const tabs = page.getByRole('tablist', { name: 'Secções da configuração' });
      await tabs.getByRole('tab', { name: 'Serviços' }).click();
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toHaveCount(1);
      await tabs.getByRole('tab', { name: 'Máquinas' }).click();
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toHaveCount(1);
      await tabs.getByRole('tab', { name: 'Funcionários' }).click();
      await expect(page.getByRole('heading', { name: 'Contas de funcionários' })).toBeVisible();
      await tabs.getByRole('tab', { name: 'Tipos' }).click();
      await expect(page.getByRole('button', { name: 'Atualizar tipos' })).toBeVisible();
    },
  },
  {
    id: 'configuracao-carga',
    route: '/configuracao',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByText('A carregar dados do gabinete.')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 10. Equipa (/equipa)
  {
    id: 'equipa-vazio',
    route: '/equipa',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Nenhum gabinete registado para a organização')).toBeVisible();
      await expect(page.getByText('Ainda não existem funcionários')).toBeVisible();
    },
  },
  {
    id: 'equipa-erro',
    route: '/equipa',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByText('Todos os gabinetes (2)')).toBeVisible();
      await expect(page.locator('gf-alert')).toBeVisible();
    },
  },
  {
    id: 'equipa-carga',
    route: '/equipa',
    options: { state: 'loading', loadingPaths: ['/api/team/members'] },
    ready: async (page) => {
      await expect(page.getByText('Todos os gabinetes (2)')).toBeVisible();
      await expect(page.getByText('A carregar funcionários.')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 11. Horários (/horarios)
  {
    id: 'horarios-vazio',
    route: '/horarios',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Sem perfis de agenda')).toBeVisible();
    },
  },
  {
    id: 'horarios-erro',
    route: '/horarios',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'horarios-carga',
    route: '/horarios',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByTestId('schedules-loading')).toBeVisible();
    },
  },

  // 12. Módulos (/modulos)
  {
    id: 'modulos-vazio',
    route: '/modulos',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Sem módulos registados')).toBeVisible();
    },
  },
  {
    id: 'modulos-erro',
    route: '/modulos',
    options: { state: 'error' },
    ready: async (page) => {
      await expect(page.getByText('Não foi possível verificar as licenças.')).toBeVisible();
    },
  },
  {
    id: 'modulos-carga',
    route: '/modulos',
    options: { state: 'loading' },
    ready: async (page) => {
      await expect(page.getByText('A verificar licenças…')).toBeAttached();
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },

  // 13. Escolher gabinete (/estabelecimentos)
  {
    id: 'estabelecimentos-vazio',
    route: '/estabelecimentos',
    options: { state: 'empty' },
    ready: async (page) => {
      await expect(page.getByText('Sem gabinetes ativos')).toBeVisible();
    },
  },
  {
    id: 'estabelecimentos-erro',
    route: '/estabelecimentos',
    options: { state: 'error', errorPaths: ['/api/auth/establishments'] },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'estabelecimentos-carga',
    route: '/estabelecimentos',
    options: { state: 'loading', loadingPaths: ['/api/auth/establishments'] },
    ready: async (page) => {
      await expect(page.getByTestId('establishments-loading')).toBeVisible();
    },
  },

  {
    id: 'lojas-publico-carga',
    route: '/lojas',
    options: { role: 'anonymous', state: 'loading' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(page.getByRole('status')).toHaveText('A carregar estabelecimentos.');
    },
  },
  {
    id: 'lojas-publico-vazio',
    route: '/lojas',
    options: { role: 'anonymous', state: 'empty' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(page.getByText('Sem estabelecimentos disponíveis')).toBeVisible();
    },
  },
  {
    id: 'lojas-publico-erro',
    route: '/lojas',
    options: { role: 'anonymous', state: 'error' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },

  // 14. Página pública (/g/clinica-tejo) e Marcação pública (/marcar/clinica-tejo)
  {
    id: 'pagina-publica-vazio',
    route: '/g/clinica-tejo',
    options: { role: 'anonymous', state: 'empty' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Clínica Tejo · Essencial' }),
      ).toBeVisible();
    },
  },
  {
    id: 'pagina-publica-nao-encontrado',
    route: '/g/inexistente',
    options: { role: 'anonymous', state: 'loaded' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Página não encontrada' }),
      ).toBeVisible();
      await expect(page.getByRole('link', { name: 'Ver estabelecimentos' })).toBeVisible();
    },
  },
  {
    id: 'pagina-publica-erro-servidor',
    route: '/g/clinica-tejo',
    options: { role: 'anonymous', state: 'error' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Não foi possível carregar a página' }),
      ).toBeVisible();
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'pagina-publica-carga',
    route: '/g/clinica-tejo',
    options: { role: 'anonymous', state: 'loading' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(page.locator('gf-skeleton').first()).toBeVisible();
    },
  },
  {
    id: 'pagina-publica-erro-inesperado',
    route: '/g/clinica-tejo',
    options: { role: 'anonymous', state: 'loaded' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    prepare: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Clínica Tejo · Lisboa' }),
      ).toBeVisible();
      await page.evaluate(() => {
        window.dispatchEvent(
          new ErrorEvent('error', { message: 'teste', error: new Error('teste') }),
        );
      });
    },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Ocorreu um erro inesperado' }),
      ).toBeVisible();
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-indisponivel',
    route: '/marcar/clinica-tejo',
    options: { role: 'anonymous', state: 'empty' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Marcação online indisponível' }),
      ).toBeVisible();
      await expect(page.getByRole('link', { name: 'Ver página inicial' })).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-nao-encontrado',
    route: '/marcar/inexistente',
    options: { role: 'anonymous', state: 'loaded' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Página não encontrada' }),
      ).toBeVisible();
      await expect(page.getByRole('link', { name: 'Ver estabelecimentos' })).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-erro-servidor',
    route: '/marcar/clinica-tejo',
    options: { role: 'anonymous', state: 'error' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Não foi possível carregar a página' }),
      ).toBeVisible();
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-carga',
    route: '/marcar/clinica-tejo',
    options: {
      role: 'anonymous',
      state: 'loading',
      loadingPaths: [/^\/api\/public\/booking\/[^/]+\/slots$/],
    },
    viewports: PUBLIC_STATE_VIEWPORTS,
    prepare: async (page) => {
      await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
    },
    ready: async (page) => {
      await expect(page.getByText('A procurar horários livres…')).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-erro-inesperado',
    route: '/marcar/clinica-tejo',
    options: { role: 'anonymous', state: 'loaded' },
    viewports: PUBLIC_STATE_VIEWPORTS,
    prepare: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Marcação online' })).toBeVisible();
      await page.evaluate(() => {
        window.dispatchEvent(
          new ErrorEvent('error', { message: 'teste', error: new Error('teste') }),
        );
      });
    },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Ocorreu um erro inesperado' }),
      ).toBeVisible();
      await expect(page.getByRole('button', { name: 'Tentar novamente' })).toBeVisible();
    },
  },

  // 15. Conta (/conta), Ecrã bloqueado (/bloqueado), Login (/entrar)
  {
    id: 'conta-forcar-alteracao',
    route: '/conta',
    options: { mustChangePassword: true },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 2, name: 'Escolha a sua palavra-passe' }),
      ).toBeVisible();
    },
  },
  {
    id: 'bloqueado-vazio',
    route: '/bloqueado',
    options: { role: 'anonymous', lockedAccount: false },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Entre no gabinete' }),
      ).toBeVisible();
    },
  },
  {
    id: 'login-erro',
    route: '/entrar',
    options: { role: 'anonymous', state: 'error', errorPaths: ['/api/auth/login'] },
    prepare: async (page) => {
      await page.getByLabel('Utilizador', { exact: true }).fill('ana.marques');
      await page.getByLabel('Palavra-passe', { exact: true }).fill('SenhaInvalida123');
      await page.getByRole('button', { name: /Entrar no gabinete/ }).click();
    },
    ready: async (page) => {
      await expect(page.locator('gf-alert [role="alert"]')).toBeVisible();
    },
  },
  {
    id: 'login-carga',
    route: '/entrar',
    options: { role: 'anonymous', state: 'loading', loadingPaths: ['/api/auth/login'] },
    prepare: async (page) => {
      await page.getByLabel('Utilizador', { exact: true }).fill('ana.marques');
      await page.getByLabel('Palavra-passe', { exact: true }).fill('SenhaValida12345');
      await page.getByRole('button', { name: /Entrar no gabinete/ }).click();
    },
    ready: async (page) => {
      await expect(page.getByRole('button', { name: /A entrar…/ })).toBeVisible();
    },
  },
];

const auditReport: Record<
  string,
  { responsive: ResponsiveFinding[]; axe: Awaited<ReturnType<typeof runAxeAudit>> }
> = {};

test.afterAll(() => {
  if (Object.keys(auditReport).length > 0) {
    mkdirSync('../.local/ui-v1', { recursive: true });
    writeFileSync(
      `../.local/ui-v1/states-audit-${process.pid}.json`,
      JSON.stringify(auditReport, null, 2),
    );
  }
});

for (const screen of STATE_CASES) {
  const viewports = screen.viewports ?? EDGE_VIEWPORTS;
  const titleWidths = [...viewports]
    .map((v) => v.width)
    .sort((a, b) => b - a)
    .join(', ');
  test(`${screen.id} (${titleWidths})`, async ({ page }) => {
    const api = await installMockApi(page, screen.options);
    const orderedViewports = [...viewports].sort((a, b) => b.width - a.width);

    await page.setViewportSize(orderedViewports[0]);
    await page.goto(screen.route);
    if (screen.prepare) {
      await screen.prepare(page);
    }
    await screen.ready(page);

    for (const viewport of orderedViewports) {
      await page.setViewportSize(viewport);
      await screen.ready(page);
      await stabilizePage(page);

      const label = `${screen.id}@${viewport.width}`;
      await expect.soft(page).toHaveScreenshot(`${screen.id}-${viewport.width}.png`, {
        fullPage: true,
      });

      await expectNoHorizontalOverflow(page, label);

      const responsive =
        viewport.width === 390 || viewport.width === 1024 ? await auditResponsiveLayout(page) : [];
      const axe = await runAxeAudit(page);
      if (responsive.length > 0 || axe.length > 0) {
        auditReport[label] = { responsive, axe };
      }
      expect.soft(responsive, `Defeitos responsivos/alvos <40px em ${label}`).toEqual([]);
      expect.soft(axe, `Violações axe WCAG em ${label}`).toEqual([]);
    }

    await screen.recover?.(page);
    await api.releasePending();
    api.assertClean();
  });
}
