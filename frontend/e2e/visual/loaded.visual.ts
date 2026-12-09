import { expect, test, type Locator, type Page } from '@playwright/test';
import { mkdirSync, writeFileSync } from 'node:fs';
import {
  auditResponsiveLayout,
  expectNoHorizontalOverflow,
  ResponsiveFinding,
  runAxeAudit,
  stabilizePage,
  VISUAL_VIEWPORTS,
} from './audit';
import { installMockApi, type MockApiOptions } from './mock-api';

interface LoadedScreenCase {
  id: string;
  route: string;
  options?: MockApiOptions;
  auditAllViewports?: boolean;
  prepare?: (page: Page) => Promise<void>;
  ready: (page: Page) => Promise<void>;
  checkKeyboard?: (page: Page) => Promise<void>;
}

async function expectVisibleFocus(control: Locator): Promise<void> {
  await expect(control).toBeFocused();
  await expect(control).toHaveCSS('outline-style', 'solid');
  await expect(control).toHaveCSS('outline-width', '2px');
}

const LOADED_CASES: LoadedScreenCase[] = [
  {
    id: 'hoje-carregado',
    route: '/hoje',
    auditAllViewports: true,
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
      await expect(page.getByText('Marcações hoje')).toBeVisible();
    },
  },
  {
    id: 'hoje-profissional-carregado',
    route: '/hoje',
    auditAllViewports: true,
    options: { role: 'practitioner' },
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Hoje' })).toBeVisible();
      await expect(page.getByText('Está a ver apenas a sua agenda.')).toBeVisible();
    },
  },
  {
    id: 'agenda-dia-carregado',
    route: '/agenda',
    auditAllViewports: true,
    ready: async (page) => {
      await expect(page.getByRole('region', { name: 'Agenda de marcações' })).toBeVisible();
      await expect(
        page.viewportSize()!.width < 768
          ? page.getByRole('region', { name: 'Lista de marcações' })
          : page.locator('.resource-appointment').first(),
      ).toBeVisible();
    },
  },
  {
    id: 'agenda-semana-carregado',
    route: '/agenda',
    auditAllViewports: true,
    prepare: async (page) => {
      await page.getByRole('button', { name: 'Semana', exact: true }).click();
    },
    ready: async (page) => {
      await expect(
        page.viewportSize()!.width < 768
          ? page.getByRole('region', { name: 'Lista de marcações' })
          : page.locator('.calendar.week'),
      ).toBeVisible();
    },
  },
  {
    id: 'agenda-profissional-carregado',
    route: '/agenda',
    auditAllViewports: true,
    options: { role: 'practitioner' },
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'A minha agenda' })).toBeVisible();
      await expect(
        page.viewportSize()!.width < 768
          ? page.getByRole('region', { name: 'Lista de marcações' })
          : page.locator('.resource-appointment').first(),
      ).toBeVisible();
    },
  },
  {
    id: 'pacientes-lista-carregado',
    route: '/pacientes',
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Clientes' })).toBeVisible();
      await expect(page.getByText('Beatriz Almeida Costa')).toBeVisible();
    },
  },
  {
    id: 'pacientes-ficha-carregado',
    route: '/pacientes/pat-1',
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Beatriz Almeida Costa' }),
      ).toBeVisible();
      await expect(
        page.getByText('Reavaliação da mobilidade articular do ombro direito'),
      ).toBeVisible();
    },
  },
  {
    id: 'pacientes-ficha-rececao-carregado',
    route: '/pacientes/pat-1',
    options: { role: 'reception' },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Beatriz Almeida Costa' }),
      ).toBeVisible();
      await expect(
        page.getByRole('heading', { level: 2, name: 'Marcações do cliente' }),
      ).toBeVisible();
    },
  },
  {
    id: 'caixa-carregado',
    route: '/caixa',
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Caixa' })).toBeVisible();
      await expect(page.getByText('Saldo esperado na gaveta')).toBeVisible();
    },
  },
  {
    id: 'vendas-carregado',
    route: '/vendas',
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'POS' })).toBeVisible();
      await expect(page.getByText('Fita Neuromuscular Kinesio 5 m')).toBeVisible();
    },
  },
  {
    id: 'artigos-carregado',
    route: '/artigos',
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Artigos' })).toBeVisible();
      await expect(page.getByText('Banda Elástica de Resistência Média')).toBeVisible();
    },
  },
  {
    id: 'relatorios-carregado',
    route: '/relatorios',
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Relatórios' })).toBeVisible();
      await expect(
        page.getByText('Contagens conferidas em todos os meios de pagamento'),
      ).toBeVisible();
    },
  },
  {
    id: 'relatorios-atividade-carregado',
    route: '/relatorios',
    prepare: async (page) => {
      await page.getByRole('button', { name: /Produtividade e vendas/ }).click();
    },
    ready: async (page) => {
      await expect(page.getByText('Desempenho por profissional')).toBeVisible();
    },
  },
  {
    id: 'configuracao-carregado',
    route: '/configuracao',
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Configuração' })).toBeVisible();
      const tabs = page.getByRole('tablist', { name: 'Secções da configuração' });
      await expect(tabs.getByRole('tab', { name: 'Serviços' })).toBeVisible();

      await tabs.getByRole('tab', { name: 'Serviços' }).click();
      await expect(page.getByText('Fisioterapia Motora').first()).toBeVisible();

      await tabs.getByRole('tab', { name: 'Máquinas' }).click();
      await expect(page.getByText('Laser Terapêutico L1', { exact: true })).toBeVisible();

      await tabs.getByRole('tab', { name: 'Tipos' }).click();
      const serviceTypes = page.getByRole('tab', { name: 'Tipos de serviço' });
      await serviceTypes.focus();
      await serviceTypes.press('ArrowRight');
      const specialties = page.getByRole('tab', { name: 'Especialidades', selected: true });
      await expect(specialties).toBeFocused();
      await expect(
        page
          .getByRole('tabpanel', { name: 'Especialidades' })
          .getByText('Osteopata', { exact: true }),
      ).toBeVisible();
      await specialties.press('ArrowLeft');
      await expect(serviceTypes).toHaveAttribute('aria-selected', 'true');
      await serviceTypes.blur();

      await tabs.getByRole('tab', { name: 'Funcionários' }).click();
      await expect(page.getByText('Contas de funcionários')).toBeVisible();

      await tabs.getByRole('tab', { name: 'Gabinete' }).click();
      await expect(page.getByRole('heading', { name: 'Identifique o gabinete' })).toBeVisible();
      await expect(page.getByText('Clínica Tejo · Lisboa').first()).toBeVisible();
    },
  },
  {
    id: 'equipa-carregado',
    route: '/equipa',
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Equipa e gabinetes' }),
      ).toBeVisible();
      await expect(page.getByText('Todos os gabinetes (2)')).toBeVisible();
      await expect(page.getByRole('button', { name: /Dr\. Rui Tavares/ })).toBeVisible();
    },
  },
  {
    id: 'horarios-carregado',
    route: '/horarios',
    prepare: async (page) => {
      await page.getByRole('button', { name: 'Dra. Ana Marques' }).click();
    },
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Horários' })).toBeVisible();
      await expect(page.getByText('Horário de Dra. Ana Marques')).toBeVisible();
    },
  },
  {
    id: 'modulos-carregado',
    route: '/modulos',
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Módulos da organização' }),
      ).toBeVisible();
      await expect(page.getByRole('heading', { level: 2, name: 'Marcação online' })).toBeVisible();
    },
  },
  {
    id: 'estabelecimentos-carregado',
    route: '/estabelecimentos',
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Escolher gabinete' }),
      ).toBeVisible();
      await expect(page.getByText('Clínica Tejo · Porto')).toBeVisible();
    },
  },
  {
    id: 'conta-carregado',
    route: '/conta',
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 2, name: 'Alterar palavra-passe' }),
      ).toBeVisible();
    },
  },
  {
    id: 'bloqueado-carregado',
    route: '/bloqueado',
    options: { role: 'anonymous', lockedAccount: true },
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Ecrã bloqueado' })).toBeVisible();
      await expect(page.getByText('Ana Marques')).toBeVisible();
    },
  },
  {
    id: 'pagina-publica-carregado',
    route: '/g/clinica-tejo',
    options: { role: 'anonymous' },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Clínica Tejo · Lisboa' }),
      ).toBeVisible();
      await expect(page.getByRole('link', { name: 'Marcar', exact: true }).first()).toBeVisible();
      await expect(page.getByTestId('equipment-status-badge').first()).toBeVisible();
    },
    checkKeyboard: async (page) => {
      const heroBookingLink = page
        .locator('#main')
        .getByRole('link', { name: 'Marcar', exact: true })
        .first();
      const pillRadius = await heroBookingLink.evaluate(
        (link) => getComputedStyle(link).borderTopLeftRadius,
      );
      await page.getByRole('heading', { name: 'Contactos e localização' }).scrollIntoViewIfNeeded();
      const stickyBooking = page.getByRole('complementary', { name: 'Marcação rápida' });
      await expect(stickyBooking).toContainText('Próxima vaga');
      await expect(page.getByRole('main')).toHaveCSS('padding-bottom', '24px');
      await expect(page.getByRole('contentinfo')).toHaveCSS('padding-bottom', '88px');
      await expect(stickyBooking).toHaveScreenshot('pagina-publica-barra-fixa-390.png');
      await expect(stickyBooking.getByRole('link', { name: 'Marcar', exact: true })).toHaveCSS(
        'border-top-left-radius',
        pillRadius,
      );
      await expect(page.getByRole('link', { name: /Abrir direções/ })).toHaveAttribute(
        'href',
        /^https:\/\/www\.google\.com\/maps\/dir\/\?api=1&destination=/,
      );
    },
  },
  {
    id: 'lojas-publico-carregado',
    route: '/lojas',
    options: { role: 'anonymous' },
    auditAllViewports: true,
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Clínica Tejo' })).toBeVisible();
      await expect(page.getByRole('group', { name: 'Filtrar por zona' })).toBeVisible();
    },
    checkKeyboard: async (page) => {
      await page.keyboard.press('Tab');
      await expectVisibleFocus(
        page.getByRole('link', { name: 'Saltar para o conteúdo principal' }),
      );
      await page.keyboard.press('Enter');
      await expect(page.getByRole('main')).toBeFocused();
    },
  },
  {
    id: 'marcar-publico-servicos-carregado',
    route: '/marcar/clinica-tejo',
    options: { role: 'anonymous' },
    ready: async (page) => {
      await expect(page.getByRole('heading', { level: 1, name: 'Marcação online' })).toBeVisible();
      await expect(
        page.locator('gf-public-header').getByText('Clínica Tejo · Lisboa'),
      ).toBeVisible();
      await expect(page.getByRole('button', { name: /Fisioterapia Motora/ })).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-vagas-carregado',
    route: '/marcar/clinica-tejo',
    options: { role: 'anonymous' },
    prepare: async (page) => {
      await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
    },
    ready: async (page) => {
      // Slots render once in the period grid; there are no per-practitioner cards.
      await expect(page.getByRole('button', { name: /14:00–14:45/ }).first()).toBeVisible();
    },
  },
  {
    id: 'marcar-publico-profissional-pre-selecionado',
    route: '/marcar/clinica-tejo?profissional=prac-ana',
    options: { role: 'anonymous' },
    auditAllViewports: true,
    prepare: async (page) => {
      await expect(
        page
          .getByRole('region', { name: 'Serviço' })
          .getByText('Dra. Ana Marques', { exact: true }),
      ).toBeVisible();
      await page.getByRole('button', { name: /Fisioterapia Motora/ }).click();
    },
    ready: async (page) => {
      const select = page.getByRole('combobox', { name: 'Com quem prefere marcar?' });
      await expect(select).toHaveValue('prac-ana');
      const photo = page.locator('gf-public-avatar img');
      await expect(photo).toBeVisible();
      await expect
        .poll(() => photo.evaluate((img) => (img as HTMLImageElement).naturalWidth))
        .toBeGreaterThan(0);
      await expect(page.getByRole('button', { name: /14:00–14:45/ })).toBeVisible();
      const summary =
        (page.viewportSize()?.width ?? 0) < 1024
          ? page.getByRole('group', { name: 'Serviço selecionado' })
          : page.getByRole('complementary', { name: 'Resumo da marcação' });
      await expect(summary).not.toContainText('Dra. Ana Marques');
      await expect(page.getByRole('button', { name: 'Alterar serviço', exact: true })).toHaveCount(
        1,
      );
    },
    checkKeyboard: async (page) => {
      await page.getByRole('heading', { name: 'Horário', exact: true }).focus();
      await page.keyboard.press('Tab');
      await expectVisibleFocus(page.getByRole('button', { name: 'Alterar serviço', exact: true }));
      await page.keyboard.press('Tab');
      await expectVisibleFocus(page.getByRole('combobox', { name: 'Com quem prefere marcar?' }));
    },
  },
  {
    id: 'area-cliente-pedidos-carregado',
    route: '/marcar/clinica-tejo/conta',
    options: { role: 'anonymous', portalSession: true },
    auditAllViewports: true,
    ready: async (page) => {
      const header = page.getByRole('banner');
      await expect(header.getByText('Clínica Tejo · Lisboa')).toBeVisible();
      await expect(header.getByRole('link', { name: 'Página inicial' })).toHaveAttribute(
        'href',
        '/g/clinica-tejo',
      );
      await expect(page.getByRole('heading', { name: 'Os meus pedidos' })).toBeVisible();
      const bookingLink = page.getByRole('link', { name: 'Fazer um pedido', exact: true });
      await expect(bookingLink).toHaveCount(1);
      await expect(bookingLink).toHaveAttribute('href', '/marcar/clinica-tejo?conta=1');
      const upcoming = page.getByRole('region', { name: 'Próximas' });
      await expect(upcoming.getByText('Sexta-feira, 16 de outubro às 14:00')).toBeVisible();
      await expect(upcoming.getByText('Aguarda confirmação')).toBeVisible();
      await expect(upcoming.getByText('Aceite')).toBeVisible();
      await expect(
        page.getByRole('region', { name: 'Anteriores' }).getByText('Concluído'),
      ).toBeVisible();
    },
    checkKeyboard: async (page) => {
      await page.getByRole('main').focus();
      await page.keyboard.press('Tab');
      await expectVisibleFocus(
        page.getByRole('button', { name: 'Atualizar pedidos', exact: true }),
      );
      await page.keyboard.press('Tab');
      await expectVisibleFocus(page.getByRole('link', { name: 'Fazer um pedido', exact: true }));
    },
  },
  {
    id: 'login-carregado',
    route: '/entrar',
    options: { role: 'anonymous' },
    ready: async (page) => {
      await expect(
        page.getByRole('heading', { level: 1, name: 'Entrada da equipa' }),
      ).toBeVisible();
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
      `../.local/ui-v1/loaded-audit-${process.pid}.json`,
      JSON.stringify(auditReport, null, 2),
    );
  }
});

for (const screen of LOADED_CASES) {
  test(`${screen.id} (1440, 1024, 390)`, async ({ page }) => {
    const api = await installMockApi(page, screen.options);

    // Start at 1440px so actions like "Semana" in Agenda are visible before testing 1024 and 390.
    const orderedViewports = [...VISUAL_VIEWPORTS].sort((a, b) => b.width - a.width);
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

      if (screen.auditAllViewports || viewport.width === 390 || viewport.width === 1440) {
        const responsive =
          screen.auditAllViewports || viewport.width === 390
            ? await auditResponsiveLayout(page)
            : [];
        const axe = await runAxeAudit(page);
        if (responsive.length > 0 || axe.length > 0) {
          auditReport[label] = { responsive, axe };
        }
        expect.soft(responsive, `Defeitos responsivos/alvos <44px em ${label}`).toEqual([]);
        expect.soft(axe, `Violações axe WCAG em ${label}`).toEqual([]);
      }
    }

    await screen.checkKeyboard?.(page);
    api.assertClean();
  });
}
