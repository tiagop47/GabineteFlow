import {
  confirmDraftDeparture,
  confirmFormDeparture,
  confirmPosDeparture,
} from './core/pos-draft.guard';
import { Routes } from '@angular/router';
import {
  administrator,
  authenticated,
  teamManager,
  permitted,
  agendaReader,
  licensed,
} from './core/auth';
import { rootLanding } from './features/online-booking/root-landing';
export const routes: Routes = [
  {
    // Isolated tablet signing mode: no staff guard, outside the authenticated shell.
    path: 'assinar',
    canDeactivate: [confirmFormDeparture],
    title: 'Assinar documento · GabineteFlow',
    loadComponent: () => import('./features/signing/signing-session').then((m) => m.SigningSession),
  },
  {
    path: 'bloqueado',
    title: 'Ecrã bloqueado · GabineteFlow',
    loadComponent: () => import('./features/screen-lock/screen-lock').then((m) => m.ScreenLockPage),
  },
  {
    path: 'estabelecimentos',
    title: 'Escolher gabinete · GabineteFlow',
    loadComponent: () =>
      import('./features/establishments/establishments').then((m) => m.Establishments),
  },
  {
    // Public store chooser of the installation: anonymous, outside the authenticated shell.
    path: 'lojas',
    title: 'Estabelecimentos · GabineteFlow',
    loadComponent: () =>
      import('./features/online-booking/public-stores').then((m) => m.PublicStores),
  },
  {
    // Public clinic homepage: anonymous, outside the authenticated shell.
    path: 'g/:slug',
    title: 'GabineteFlow',
    loadComponent: () => import('./features/online-booking/public-home').then((m) => m.PublicHome),
  },
  {
    path: 'confirmar/:token',
    title: 'Confirmar consulta · GabineteFlow',
    loadComponent: () =>
      import('./features/public-confirmation/public-appointment-confirmation').then(
        (m) => m.PublicAppointmentConfirmation,
      ),
  },
  {
    path: 'vaga/:token',
    title: 'Oferta de vaga · GabineteFlow',
    loadComponent: () =>
      import('./features/public-waitlist-offer/public-waitlist-offer').then(
        (m) => m.PublicWaitlistOffer,
      ),
  },
  {
    // Public booking page: anonymous, outside the authenticated shell.
    path: 'marcar/:slug',
    canDeactivate: [confirmFormDeparture],
    runGuardsAndResolvers: 'pathParamsChange',
    title: 'Marcação online',
    loadComponent: () =>
      import('./features/online-booking/public-booking').then((m) => m.PublicBooking),
  },
  {
    path: 'marcar/:slug/conta',
    canDeactivate: [confirmFormDeparture],
    runGuardsAndResolvers: 'pathParamsChange',
    title: 'Área de cliente · GabineteFlow',
    loadComponent: () =>
      import('./features/online-booking/patient-portal').then((m) => m.PatientPortal),
  },
  {
    // Own password: outside the shell so it is reachable while the account is restricted to this screen.
    path: 'conta',
    title: 'A minha conta · GabineteFlow',
    canActivate: [authenticated],
    canDeactivate: [confirmDraftDeparture],
    loadComponent: () => import('./features/account/account').then((m) => m.Account),
  },
  {
    path: 'entrar',
    title: 'Entrar · GabineteFlow',
    loadComponent: () => import('./features/login/login').then((m) => m.Login),
  },
  {
    path: '',
    pathMatch: 'full',
    canActivate: [rootLanding],
    children: [],
  },
  {
    path: '',
    canActivate: [authenticated],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      {
        path: 'modulos',
        title: 'Módulos · GabineteFlow',
        loadComponent: () => import('./features/modules/modules').then((m) => m.Modules),
      },
      {
        path: 'agenda-inteligente',
        canDeactivate: [confirmDraftDeparture],
        title: 'Agenda Inteligente · GabineteFlow',
        canActivate: [permitted('Patients.Manage'), licensed('SmartScheduling')],
        runGuardsAndResolvers: 'always',
        loadComponent: () =>
          import('./features/smart-scheduling/smart-scheduling').then((m) => m.SmartScheduling),
      },
      {
        path: 'funcionarios',
        title: 'Funcionários · GabineteFlow',
        canActivate: [teamManager],
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        data: { mode: 'employees' },
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      {
        path: 'gabinetes',
        title: 'Gabinetes · GabineteFlow',
        canActivate: [teamManager],
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        data: { mode: 'establishments' },
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      {
        path: 'horarios',
        canDeactivate: [confirmDraftDeparture],
        title: 'Horários · GabineteFlow',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Availability.Manage')],
        loadComponent: () => import('./features/availability/schedules').then((m) => m.Schedules),
      },
      {
        path: 'equipa',
        title: 'Equipa e gabinetes · GabineteFlow',
        canActivate: [teamManager],
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      {
        path: 'meu-gabinete',
        title: 'O meu gabinete · GabineteFlow',
        loadComponent: () => import('./features/personal/personal').then((m) => m.Personal),
      },
      {
        path: 'minhas-comunicacoes',
        title: 'Os meus avisos · GabineteFlow',
        data: { communications: true },
        loadComponent: () => import('./features/personal/personal').then((m) => m.Personal),
      },
      {
        path: 'hoje',
        canDeactivate: [confirmDraftDeparture],
        canActivate: [agendaReader],
        runGuardsAndResolvers: 'always',
        title: 'Hoje · GabineteFlow',
        loadComponent: () => import('./features/today/today').then((m) => m.Today),
      },
      {
        path: 'maquinas-hoje',
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Agenda.ReadTeam', 'Agenda.ReadBoard')],
        title: 'Máquinas hoje · GabineteFlow',
        loadComponent: () =>
          import('./features/equipment/equipment-board').then((m) => m.EquipmentBoardPage),
      },
      {
        path: 'agenda',
        canDeactivate: [confirmDraftDeparture],
        canActivate: [agendaReader],
        runGuardsAndResolvers: 'always',
        title: 'Agenda · GabineteFlow',
        loadComponent: () => import('./features/agenda/agenda').then((m) => m.Agenda),
      },
      {
        path: 'pacientes',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Patients.Manage')],
        canDeactivate: [confirmDraftDeparture],
        title: 'Clientes · GabineteFlow',
        loadComponent: () => import('./features/patients/patients').then((m) => m.Patients),
      },
      {
        path: 'pacientes/:id',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Patients.Manage')],
        canDeactivate: [confirmDraftDeparture],
        title: 'Ficha do cliente · GabineteFlow',
        loadComponent: () =>
          import('./features/patients/patient-detail').then((m) => m.PatientDetail),
      },
      {
        path: 'caixa',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Finance.Read')],
        canDeactivate: [confirmDraftDeparture],
        title: 'Caixa · GabineteFlow',
        loadComponent: () =>
          import('./features/cash-register/cash-register').then((m) => m.CashRegister),
      },
      {
        path: 'vendas',
        runGuardsAndResolvers: 'always',
        canDeactivate: [confirmPosDeparture],
        canActivate: [permitted('Finance.Read')],
        title: 'POS · GabineteFlow',
        loadComponent: () => import('./features/sales/sales').then((m) => m.Sales),
      },
      {
        path: 'vendas/historico',
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Finance.Read')],
        title: 'Histórico de vendas · GabineteFlow',
        loadComponent: () => import('./features/sales/sales-history').then((m) => m.SalesHistory),
      },
      {
        path: 'vales',
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Finance.Read')],
        title: 'Vales de oferta · GabineteFlow',
        loadComponent: () => import('./features/sales/gift-vouchers').then((m) => m.GiftVouchers),
      },
      {
        path: 'equipamentos',
        title: 'Máquinas · GabineteFlow',
        canActivate: [administrator],
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        loadComponent: () => import('./features/equipment/equipment').then((m) => m.EquipmentPage),
      },
      {
        path: 'artigos',
        runGuardsAndResolvers: 'always',
        canActivate: [administrator],
        canDeactivate: [confirmDraftDeparture],
        title: 'Artigos · GabineteFlow',
        loadComponent: () => import('./features/sales/articles').then((m) => m.Articles),
      },
      {
        path: 'relatorios',
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Finance.Read'), licensed('Reports')],
        title: 'Relatórios · GabineteFlow',
        loadComponent: () => import('./features/reports/reports').then((m) => m.Reports),
      },
      {
        path: 'comunicacoes',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Communications.Manage'), licensed('Communications')],
        canDeactivate: [confirmDraftDeparture],
        title: 'Comunicações · GabineteFlow',
        loadComponent: () =>
          import('./features/communications/communications').then((m) => m.Communications),
      },
      {
        path: 'marcacao-online',
        runGuardsAndResolvers: 'always',
        title: 'Marcação online · GabineteFlow',
        canActivate: [administrator, licensed('OnlineBooking')],
        canDeactivate: [confirmDraftDeparture],
        loadComponent: () =>
          import('./features/online-booking/online-booking-settings').then(
            (m) => m.OnlineBookingSettingsPage,
          ),
      },
      {
        path: 'configuracao',
        title: 'Configuração · GabineteFlow',
        canActivate: [administrator],
        canDeactivate: [confirmDraftDeparture],
        runGuardsAndResolvers: 'always',
        loadComponent: () => import('./features/settings/settings').then((m) => m.Settings),
      },
    ],
  },
  // Unmatched paths go through rootLanding so anonymous visitors reach /lojas instead of the staff login.
  { path: '**', redirectTo: '/' },
];
