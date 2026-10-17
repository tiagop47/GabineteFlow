import { Routes } from '@angular/router';
import { administrator, authenticated } from './core/auth';
export const routes: Routes = [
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
      { path: '', pathMatch: 'full', redirectTo: 'hoje' },
      {
        path: 'hoje',
        title: 'Hoje · GabineteFlow',
        data: { today: true },
        loadComponent: () => import('./features/agenda/agenda').then((m) => m.Agenda),
      },
      {
        path: 'agenda',
        title: 'Agenda · GabineteFlow',
        loadComponent: () => import('./features/agenda/agenda').then((m) => m.Agenda),
      },
      {
        path: 'pacientes',
        title: 'Pacientes · GabineteFlow',
        loadComponent: () => import('./features/patients/patients').then((m) => m.Patients),
      },
      {
        path: 'pacientes/:id',
        title: 'Ficha do paciente · GabineteFlow',
        loadComponent: () =>
          import('./features/patients/patient-detail').then((m) => m.PatientDetail),
      },
      {
        path: 'caixa',
        title: 'Caixa & Reconciliação · GabineteFlow',
        loadComponent: () =>
          import('./features/cash-register/cash-register').then((m) => m.CashRegister),
      },
      {
        path: 'relatorios',
        title: 'Módulo de Relatórios · GabineteFlow',
        loadComponent: () => import('./features/reports/reports').then((m) => m.Reports),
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
