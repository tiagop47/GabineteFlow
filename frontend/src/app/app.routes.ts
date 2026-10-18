import { Routes } from '@angular/router';
import { administrator, authenticated, teamManager, permitted, agendaReader } from './core/auth';
export const routes: Routes = [
  {
    path: 'recuperar-acesso', title: 'Recuperar acesso · GabineteFlow',
    loadComponent: () => import('./features/login/password-recovery').then(m => m.PasswordRecovery),
  },
  {
    path: 'repor-palavra-passe', title: 'Repor palavra-passe · GabineteFlow', data: { reset: true },
    loadComponent: () => import('./features/login/password-recovery').then(m => m.PasswordRecovery),
  },
  {
    path: 'estabelecimentos',
    title: 'Escolher estabelecimento · GabineteFlow',
    loadComponent: () =>
      import('./features/establishments/establishments').then((m) => m.Establishments),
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
        path: 'funcionarios', title: 'Funcionários · GabineteFlow', canActivate: [teamManager], data: { mode: 'employees' },
        loadComponent: () => import('./features/team/team').then(m => m.Team),
      },
      {
        path: 'gabinetes', title: 'Gabinetes · GabineteFlow', canActivate: [teamManager], data: { mode: 'establishments' },
        loadComponent: () => import('./features/team/team').then(m => m.Team),
      },
      {
        path: 'horarios', title: 'Horários · GabineteFlow', canActivate: [permitted('Availability.Manage')],
        loadComponent: () => import('./features/availability/schedules').then(m => m.Schedules),
      },
      {
        path: 'equipa',
        title: 'Funcionários · GabineteFlow',
        canActivate: [teamManager],
        loadComponent: () => import('./features/team/team').then((m) => m.Team),
      },
      { path: '', pathMatch: 'full', redirectTo: 'hoje' },
      {
        path: 'meu-gabinete', title: 'O meu gabinete · GabineteFlow',
        loadComponent: () => import('./features/personal/personal').then(m => m.Personal),
      },
      {
        path: 'minhas-comunicacoes', title: 'Os meus avisos · GabineteFlow',
        data: { communications: true },
        loadComponent: () => import('./features/personal/personal').then(m => m.Personal),
      },
      {
        path: 'hoje',
        canActivate: [agendaReader],
        title: 'Hoje · GabineteFlow',
        data: { today: true },
        loadComponent: () => import('./features/agenda/agenda').then((m) => m.Agenda),
      },
      {
        path: 'agenda',
        canActivate: [agendaReader],
        title: 'Agenda · GabineteFlow',
        loadComponent: () => import('./features/agenda/agenda').then((m) => m.Agenda),
      },
      {
        path: 'pacientes',
        canActivate: [permitted('Patients.Manage')],
        title: 'Pacientes · GabineteFlow',
        loadComponent: () => import('./features/patients/patients').then((m) => m.Patients),
      },
      {
        path: 'pacientes/:id',
        canActivate: [permitted('Patients.Manage')],
        title: 'Ficha do paciente · GabineteFlow',
        loadComponent: () =>
          import('./features/patients/patient-detail').then((m) => m.PatientDetail),
      },
      {
        path: 'caixa',
        canActivate: [permitted('Finance.Read')],
        title: 'Caixa & Reconciliação · GabineteFlow',
        loadComponent: () =>
          import('./features/cash-register/cash-register').then((m) => m.CashRegister),
      },
      {
        path: 'relatorios',
        canActivate: [permitted('Finance.Read')],
        title: 'Módulo de Relatórios · GabineteFlow',
        loadComponent: () => import('./features/reports/reports').then((m) => m.Reports),
      },
      {
        path: 'comunicacoes',
        canActivate: [permitted('Communications.Manage')],
        title: 'Comunicações & Campanhas · GabineteFlow',
        loadComponent: () =>
          import('./features/communications/communications').then((m) => m.Communications),
      },
      {
        path: 'configuracao',
        title: 'Configuração · GabineteFlow',
        canActivate: [administrator],
        loadComponent: () => import('./features/settings/settings').then((m) => m.Settings),
      },
    ],
  },
  { path: '**', redirectTo: 'hoje' },
];
