import { Routes } from '@angular/router';
import { administrator, authenticated, teamManager, permitted, agendaReader, licensed } from './core/auth';
export const routes: Routes = [
  {
    path: 'recuperar-acesso',
    title: 'Recuperar acesso · GabineteFlow',
    loadComponent: () =>
      import('./features/login/password-recovery').then((m) => m.PasswordRecovery),
  },
  {
    path: 'repor-palavra-passe',
    title: 'Repor palavra-passe · GabineteFlow',
    data: { reset: true },
    loadComponent: () =>
      import('./features/login/password-recovery').then((m) => m.PasswordRecovery),
  },
  {
    path: 'estabelecimentos',
    title: 'Escolher estabelecimento · GabineteFlow',
    loadComponent: () =>
      import('./features/establishments/establishments').then((m) => m.Establishments),
  },
  {
    // Public booking page: anonymous, outside the authenticated shell.
    path: 'marcar/:slug',
    title: 'Marcação online',
    loadComponent: () =>
      import('./features/online-booking/public-booking').then((m) => m.PublicBooking),
  },
  {
    path: 'entrar',
    title: 'Entrar · GabineteFlow',
    loadComponent: () => import('./features/login/login').then((m) => m.Login),
  },
  {
    path: '',
    canActivate: [authenticated],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      {
        path: 'modulos', title: 'Módulos · GabineteFlow',
        loadComponent: () => import('./features/modules/modules').then(m => m.Modules),
      },
      {
        path: 'agenda-inteligente', title: 'Agenda Inteligente · GabineteFlow',
        canActivate: [permitted('Patients.Manage'), licensed('SmartScheduling')],
        runGuardsAndResolvers: 'always',
        loadComponent: () => import('./features/smart-scheduling/smart-scheduling').then(m => m.SmartScheduling),
      },
      {
        path: 'funcionarios',
        title: 'Funcionários · GabineteFlow',
        canActivate: [teamManager],
        runGuardsAndResolvers: 'always',
        data: { mode: 'employees' },
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      {
        path: 'gabinetes',
        title: 'Gabinetes · GabineteFlow',
        canActivate: [teamManager],
        runGuardsAndResolvers: 'always',
        data: { mode: 'establishments' },
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      {
        path: 'horarios',
        title: 'Horários · GabineteFlow',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Availability.Manage')],
        loadComponent: () => import('./features/availability/schedules').then((m) => m.Schedules),
      },
      {
        path: 'equipa',
        title: 'Funcionários · GabineteFlow',
        canActivate: [teamManager],
        runGuardsAndResolvers: 'always',
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      { path: '', pathMatch: 'full', redirectTo: 'agenda' },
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
        pathMatch: 'full',
        redirectTo: 'agenda',
      },
      {
        path: 'agenda',
        canActivate: [agendaReader],
        runGuardsAndResolvers: 'always',
        title: 'Agenda · GabineteFlow',
        loadComponent: () => import('./features/agenda/agenda').then((m) => m.Agenda),
      },
      {
        path: 'pacientes',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Patients.Manage')],
        title: 'Pacientes · GabineteFlow',
        loadComponent: () => import('./features/patients/patients').then((m) => m.Patients),
      },
      {
        path: 'pacientes/:id',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Patients.Manage')],
        title: 'Ficha do paciente · GabineteFlow',
        loadComponent: () =>
          import('./features/patients/patient-detail').then((m) => m.PatientDetail),
      },
      {
        path: 'caixa',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Finance.Read')],
        title: 'Caixa · GabineteFlow',
        loadComponent: () =>
          import('./features/cash-register/cash-register').then((m) => m.CashRegister),
      },
      {
        path: 'relatorios',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Finance.Read'), licensed('Reports')],
        title: 'Relatórios · GabineteFlow',
        loadComponent: () => import('./features/reports/reports').then((m) => m.Reports),
      },
      {
        path: 'comunicacoes',
        runGuardsAndResolvers: 'always',
        canActivate: [permitted('Communications.Manage'), licensed('Communications')],
        title: 'Comunicações · GabineteFlow',
        loadComponent: () =>
          import('./features/communications/communications').then((m) => m.Communications),
      },
      {
        path: 'marcacao-online',
        title: 'Marcação online · GabineteFlow',
        canActivate: [administrator, licensed('OnlineBooking')],
        loadComponent: () =>
          import('./features/online-booking/online-booking-settings').then(
            (m) => m.OnlineBookingSettingsPage,
          ),
      },
      {
        path: 'configuracao',
        title: 'Configuração · GabineteFlow',
        canActivate: [administrator],
        runGuardsAndResolvers: 'always',
        loadComponent: () => import('./features/settings/settings').then((m) => m.Settings),
      },
    ],
  },
  { path: '**', redirectTo: 'agenda' },
];
