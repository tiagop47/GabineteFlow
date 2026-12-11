import type { EstablishmentChoice } from '../../src/app/core/auth';
import type {
  ActivityReport,
  Appointment,
  AppointmentDetails,
  Article,
  ArticleFamily,
  BlindCashCloseResult,
  Capabilities,
  CashMovement,
  CashOpeningStatus,
  CashReconciliationReport,
  CashRegisterSummary,
  CatalogType,
  ClinicalRecord,
  CommunicationsHealth,
  Equipment,
  PagedResult,
  Patient,
  PatientAppointmentHistoryItem,
  Practitioner,
  Sale,
  Service,
  TeamAgenda,
  TodayAppointment,
  TodayView,
  User,
  Workspace,
  XdContactIssue,
} from '../../src/app/core/models';
import type { LockedAccount } from '../../src/app/core/screen-lock';
import type { AgendaProfile, CreatedEstablishment, TeamMember } from '../../src/app/core/team-api';
import type { Availability } from '../../src/app/features/availability/availability-api';
import type {
  OnlineBookingReadiness,
  OnlineBookingSettings,
  PendingOnlineRequest,
  PublicBookingPage,
  PublicHomePage,
  PublicProfile,
  PublicSlot,
  PublicStoreList,
} from '../../src/app/features/online-booking/online-booking-api';

export const FIXED_NOW = '2026-10-15T10:30:00.000Z'; // 11:30 Europe/Lisbon (WEST, UTC+1)
export const FIXED_DATE = '2026-10-15';

export const BRANDING_FIXTURE = { name: 'Clínica Tejo' };

export const ESTABLISHMENT_CHOICES: EstablishmentChoice[] = [
  {
    id: 'est-lisboa',
    organizationId: 'org-tejo',
    organizationName: 'Clínica Tejo',
    name: 'Clínica Tejo · Lisboa',
    operational: true,
  },
  {
    id: 'est-porto',
    organizationId: 'org-tejo',
    organizationName: 'Clínica Tejo',
    name: 'Clínica Tejo · Porto',
    operational: true,
  },
  {
    id: 'est-coimbra',
    organizationId: 'org-tejo',
    organizationName: 'Clínica Tejo',
    name: 'Clínica Tejo · Coimbra',
    operational: false,
  },
];

export const LEADER_USER: User = {
  id: '11111111-1111-4111-8111-111111111111',
  name: 'Ana Marques',
  roles: ['Admin', 'Practitioner'],
  clinicId: 'est-lisboa',
  clinicName: 'Clínica Tejo · Lisboa',
  timeZone: 'Europe/Lisbon',
  activeModules: ['Core', 'Communications', 'OnlineBooking', 'Reports', 'XdSync'],
  organizationId: 'org-tejo',
  organizationRole: 'Leader',
  capabilities: [
    'Agenda.ReadTeam',
    'Agenda.ReadBoard',
    'Agenda.ReadOwn',
    'Appointments.Manage',
    'Patients.Manage',
    'Finance.Read',
    'Availability.Manage',
    'Clinical.Manage',
    'Slots.Search',
    'Communications.Manage',
    'Team.Manage',
  ],
  staffMemberId: 'staff-ana',
  practitionerId: 'prac-ana',
  staffProfileRequired: false,
  mustChangePassword: false,
};

export const RECEPTION_USER: User = {
  id: '22222222-2222-4222-8222-222222222222',
  name: 'Carla Sousa',
  roles: ['Reception'],
  clinicId: 'est-lisboa',
  clinicName: 'Clínica Tejo · Lisboa',
  timeZone: 'Europe/Lisbon',
  activeModules: ['Core', 'Communications', 'OnlineBooking', 'Reports', 'XdSync'],
  organizationId: 'org-tejo',
  organizationRole: 'Member',
  capabilities: [
    'Agenda.ReadTeam',
    'Agenda.ReadBoard',
    'Appointments.Manage',
    'Patients.Manage',
    'Finance.Read',
    'Slots.Search',
  ],
  staffMemberId: 'staff-carla',
  practitionerId: null,
  staffProfileRequired: false,
  mustChangePassword: false,
};

export const PRACTITIONER_USER: User = {
  id: '33333333-3333-4333-8333-333333333333',
  name: 'Dr. Rui Tavares',
  roles: ['Practitioner'],
  clinicId: 'est-lisboa',
  clinicName: 'Clínica Tejo · Lisboa',
  timeZone: 'Europe/Lisbon',
  activeModules: ['Core', 'Communications', 'OnlineBooking', 'Reports', 'XdSync'],
  organizationId: 'org-tejo',
  organizationRole: 'Member',
  capabilities: [
    'Agenda.ReadOwn',
    'Appointments.Manage',
    'Patients.Manage',
    'Clinical.Manage',
    'Slots.Search',
  ],
  staffMemberId: 'staff-rui',
  practitionerId: 'prac-rui',
  staffProfileRequired: false,
  mustChangePassword: false,
};

export const LOCKED_ACCOUNT_FIXTURE: LockedAccount = {
  username: 'Ana Marques',
  returnUrl: '/hoje',
  establishmentId: 'est-lisboa',
};

export const COMMUNICATIONS_HEALTH_FIXTURE: CommunicationsHealth = {
  mode: 'Simulated',
  sendingEnabled: true,
  smsCredits: 480,
  smsCreditsReadAt: FIXED_NOW,
  lowCreditsThreshold: 100,
  overdueMessages: 0,
  unknownMessages: 0,
  failedLast24Hours: 0,
  recentFailures: [],
  warnings: [],
};

export const PRACTITIONERS_FIXTURE: Practitioner[] = [
  {
    id: 'prac-ana',
    name: 'Dra. Ana Marques',
    typeId: 'type-fisio',
    active: true,
    linked: true,
    version: 1,
  },
  {
    id: 'prac-rui',
    name: 'Dr. Rui Tavares',
    typeId: 'type-osteo',
    active: true,
    linked: true,
    version: 1,
  },
];

export const SERVICES_FIXTURE: Service[] = [
  {
    id: 'srv-reab',
    name: 'Fisioterapia Motora',
    durationMinutes: 45,
    price: 45,
    typeId: 'type-consulta',
    equipmentId: 'eq-laser',
    active: true,
    version: 1,
  },
  {
    id: 'srv-aval',
    name: 'Avaliação Funcional Inicial',
    durationMinutes: 60,
    price: 60,
    typeId: 'type-consulta',
    equipmentId: null,
    active: true,
    version: 1,
  },
  {
    id: 'srv-dren',
    name: 'Terapia Manual Osteopática',
    durationMinutes: 30,
    price: 38.5,
    typeId: 'type-tratamento',
    equipmentId: null,
    active: true,
    version: 1,
  },
];

export const CATALOG_TYPES_FIXTURE: CatalogType[] = [
  { id: 'type-consulta', kind: 'Service', name: 'Marcação', version: 1 },
  { id: 'type-tratamento', kind: 'Service', name: 'Tratamento', version: 1 },
  { id: 'type-fisio', kind: 'Practitioner', name: 'Fisioterapeuta', version: 1 },
  { id: 'type-osteo', kind: 'Practitioner', name: 'Osteopata', version: 1 },
];

export const EQUIPMENT_FIXTURE: Equipment[] = [
  { id: 'eq-laser', name: 'Laser Terapêutico L1', active: true, version: 1 },
  { id: 'eq-ondas', name: 'Ondas de Choque OC2', active: false, version: 2 },
];

export const WORKSPACE_FIXTURE: Workspace = {
  id: 'est-lisboa',
  name: 'Clínica Tejo · Lisboa',
  timeZone: 'Europe/Lisbon',
  ticketWidthMm: 80,
  publicBookingSlug: null,
};

export const PATIENTS_FIXTURE: Patient[] = [
  {
    id: 'pat-1',
    organizationId: 'org-tejo',
    name: 'Beatriz Almeida Costa',
    email: 'beatriz.costa@exemplo.pt',
    phone: '+351912345678',
    taxNumber: '234567890',
    birthDate: '1988-04-12',
    active: true,
    version: 1,
  },
  {
    id: 'pat-2',
    organizationId: 'org-tejo',
    name: 'Duarte Nuno Figueiredo',
    email: 'duarte.figueiredo@exemplo.pt',
    phone: '+351918765432',
    taxNumber: '245678901',
    birthDate: '1975-09-23',
    active: true,
    version: 1,
  },
  {
    id: 'pat-3',
    organizationId: 'org-tejo',
    name: 'Helena Sofia Magalhães',
    email: null,
    phone: '+351934567891',
    taxNumber: '256789012',
    birthDate: '1994-11-05',
    active: true,
    version: 1,
  },
  {
    id: 'pat-4',
    organizationId: 'org-tejo',
    name: 'Joaquim Pedro Lourenço',
    email: 'joaquim.lourenco@exemplo.pt',
    phone: '+351961234567',
    taxNumber: null,
    birthDate: '1962-01-30',
    active: true,
    version: 1,
  },
];

// Today requires attendance; Agenda accepts it as optional.
export const APPOINTMENTS_FIXTURE: (Appointment & Pick<TodayAppointment, 'attendance'>)[] = [
  {
    id: 'apt-1',
    patientId: 'pat-1',
    patientName: 'Beatriz Almeida Costa',
    patientPhone: '+351912345678',
    serviceId: 'srv-reab',
    serviceName: 'Fisioterapia Motora',
    practitionerId: 'prac-ana',
    practitionerName: 'Dra. Ana Marques',
    startsAt: '2026-10-15T08:00:00.000Z', // 09:00 local
    endsAt: '2026-10-15T08:45:00.000Z', // 09:45 local
    expectedPrice: 45,
    status: 'Completed',
    attendance: 'Expected',
    version: 2,
    paymentRecorded: true,
  },
  {
    id: 'apt-2',
    patientId: 'pat-2',
    patientName: 'Duarte Nuno Figueiredo',
    patientPhone: '+351918765432',
    serviceId: 'srv-aval',
    serviceName: 'Avaliação Funcional Inicial',
    practitionerId: 'prac-ana',
    practitionerName: 'Dra. Ana Marques',
    startsAt: '2026-10-15T10:00:00.000Z', // 11:00 local
    endsAt: '2026-10-15T11:00:00.000Z', // 12:00 local (in progress at 11:30)
    expectedPrice: 60,
    status: 'Confirmed',
    attendance: 'InService',
    version: 1,
  },
  {
    id: 'apt-3',
    patientId: 'pat-3',
    patientName: 'Helena Sofia Magalhães',
    patientPhone: '+351934567891',
    serviceId: 'srv-dren',
    serviceName: 'Terapia Manual Osteopática',
    practitionerId: 'prac-rui',
    practitionerName: 'Dr. Rui Tavares',
    startsAt: '2026-10-15T10:30:00.000Z', // 11:30 local
    endsAt: '2026-10-15T11:15:00.000Z', // 12:15 local
    expectedPrice: 38.5,
    status: 'Confirmed',
    attendance: 'Arrived',
    version: 1,
  },
  {
    id: 'apt-4',
    patientId: 'pat-4',
    patientName: 'Joaquim Pedro Lourenço',
    patientPhone: '+351961234567',
    serviceId: 'srv-reab',
    serviceName: 'Fisioterapia Motora',
    practitionerId: 'prac-rui',
    practitionerName: 'Dr. Rui Tavares',
    startsAt: '2026-10-15T13:00:00.000Z', // 14:00 local
    endsAt: '2026-10-15T13:45:00.000Z', // 14:45 local
    expectedPrice: 45,
    status: 'Scheduled',
    attendance: 'Expected',
    version: 1,
  },
];

export const TEAM_AGENDA_FIXTURE: TeamAgenda = {
  resources: PRACTITIONERS_FIXTURE,
  appointments: APPOINTMENTS_FIXTURE,
};

export const ONLINE_PENDING_REQUESTS_FIXTURE: PendingOnlineRequest[] = [
  {
    id: 'req-online-1',
    version: 1,
    startsAt: '2026-10-16T09:00:00.000Z',
    endsAt: '2026-10-16T09:45:00.000Z',
    patientId: 'pat-1',
    patientName: 'Beatriz Almeida Costa',
    patientPhone: '+351912345678',
    patientEmail: 'beatriz.costa@exemplo.pt',
    serviceName: 'Fisioterapia Motora',
    practitionerName: 'Dra. Ana Marques',
    possibleDuplicates: null,
  },
];

export const TODAY_VIEW_FIXTURE: TodayView = {
  date: FIXED_DATE,
  timeZone: 'Europe/Lisbon',
  now: FIXED_NOW,
  agenda: {
    total: 4,
    pendingConfirmation: 1,
    confirmed: 2,
    completed: 1,
    remaining: 3,
    appointments: APPOINTMENTS_FIXTURE,
  },
  attention: [
    { kind: 'online-requests', count: 1 },
    { kind: 'appointments-to-confirm', count: 1 },
    { kind: 'cash-not-open', count: 1 },
  ],
  expiringPacks: {
    count: 3,
    items: [
      {
        packId: 'pack-1',
        patientId: 'pat-1',
        patientName: 'Beatriz Almeida Costa',
        remainingSessions: 2,
        expiresAt: '2026-10-22T14:30:00.000Z',
        emailFailed: false,
      },
      {
        packId: 'pack-2',
        patientId: 'pat-2',
        patientName:
          'PacienteComNomeExtremamenteLongoSemEspacosParaExercitarAQuebraDeLinhaNoMobile',
        remainingSessions: 1,
        expiresAt: '2026-10-25T09:00:00.000Z',
        emailFailed: true,
      },
    ],
  },
};

export const TODAY_EMPTY_FIXTURE: TodayView = {
  date: FIXED_DATE,
  timeZone: 'Europe/Lisbon',
  now: FIXED_NOW,
  agenda: {
    total: 0,
    pendingConfirmation: 0,
    confirmed: 0,
    completed: 0,
    remaining: 0,
    appointments: [],
  },
  attention: [],
  expiringPacks: null,
};

export const PATIENT_HISTORY_FIXTURE: PagedResult<PatientAppointmentHistoryItem> = {
  items: [
    {
      clinicId: 'est-lisboa',
      clinicName: 'Clínica Tejo · Lisboa',
      appointment: APPOINTMENTS_FIXTURE[0],
    },
    {
      clinicId: 'est-lisboa',
      clinicName: 'Clínica Tejo · Lisboa',
      appointment: APPOINTMENTS_FIXTURE[1],
    },
  ],
  page: 1,
  pageSize: 20,
  totalCount: 2,
  totalPages: 1,
};

export const CLINICAL_RECORDS_FIXTURE: ClinicalRecord[] = [
  {
    id: 'rec-1',
    version: 1,
    patientId: 'pat-1',
    appointmentId: 'apt-1',
    practitionerId: 'prac-ana',
    practitionerName: 'Dra. Ana Marques',
    type: 'Consultation',
    title: 'Reavaliação da mobilidade articular do ombro direito',
    notes:
      'Amplitude de flexão ativa melhorou 20 graus sem dor irradiada. Mantém protocolo de fortalecimento isométrico.',
    diagnosis: 'Tendinopatia do supraespinhoso em recuperação favorável.',
    prescription: 'Exercícios diários com banda elástica leve (2x12 repetições).',
    isConfidential: false,
    recordedAt: '2026-10-15T08:40:00.000Z',
    createdAt: '2026-10-15T08:40:00.000Z',
    updatedAt: null,
  },
  {
    id: 'rec-2',
    version: 1,
    patientId: 'pat-1',
    appointmentId: null,
    practitionerId: 'prac-ana',
    practitionerName: 'Dra. Ana Marques',
    type: 'Anamnesis',
    title: 'Avaliação funcional inicial',
    notes: 'Utente refere dor mecânica no ombro direito há 3 semanas após esforço.',
    diagnosis: null,
    prescription: null,
    isConfidential: true,
    recordedAt: '2026-10-01T09:15:00.000Z',
    createdAt: '2026-10-01T09:15:00.000Z',
    updatedAt: null,
  },
];

export const XD_CAPABILITIES_FIXTURE: Capabilities = {
  configured: true,
  customerRead: true,
  customerWrite: true,
  documents: true,
  pdf: false,
};

export const XD_CONTACT_ISSUES_FIXTURE: XdContactIssue[] = [
  {
    id: 'issue-1',
    patientId: 'pat-2',
    patientName: 'Duarte Nuno Figueiredo',
    field: 'Phone',
    issue: 'Conflict',
    appValue: '+351918765432',
    xdValue: '919000111',
  },
];

export const CASH_OPENING_FIXTURE: CashOpeningStatus = {
  date: FIXED_DATE,
  opened: true,
  openedAmount: 50,
  suggestedAmount: 50,
  difference: 0,
  lastCloseDate: '2026-10-14',
  movementsSinceLastClose: false,
};

export const CASH_MOVEMENTS_FIXTURE: CashMovement[] = [
  {
    id: 'mov-1',
    appointmentId: null,
    patientId: null,
    patientName: null,
    type: 'Float',
    method: 'Cash',
    amount: 50,
    description: 'Abertura de caixa',
    createdAt: '2026-10-15T07:30:00.000Z',
    createdBy: LEADER_USER.id,
  },
  {
    id: 'mov-2',
    appointmentId: 'apt-1',
    patientId: 'pat-1',
    patientName: 'Beatriz Almeida Costa',
    type: 'Income',
    method: 'Card',
    amount: 45,
    description: 'Fisioterapia Motora',
    createdAt: '2026-10-15T08:50:00.000Z',
    createdBy: LEADER_USER.id,
  },
  {
    id: 'mov-3',
    appointmentId: null,
    patientId: 'pat-2',
    patientName: 'Duarte Nuno Figueiredo',
    type: 'Income',
    method: 'Cash',
    amount: 24.5,
    description: 'Venda POS-0042',
    createdAt: '2026-10-15T09:20:00.000Z',
    createdBy: LEADER_USER.id,
  },
  {
    id: 'mov-4',
    appointmentId: null,
    patientId: null,
    patientName: null,
    type: 'Expense',
    method: 'Cash',
    amount: 8.5,
    description: 'Consumíveis clínicos',
    createdAt: '2026-10-15T09:45:00.000Z',
    createdBy: LEADER_USER.id,
  },
];

export const CASH_SUMMARY_FIXTURE: CashRegisterSummary = {
  date: FIXED_DATE,
  totalCashIncome: 24.5,
  totalCardIncome: 45,
  totalMbWayIncome: 0,
  totalBankTransferIncome: 0,
  totalOtherIncome: 0,
  totalIncome: 69.5,
  totalFloat: 50,
  totalExpense: 8.5,
  totalWithdrawal: 0,
  expectedCashDrawer: 66,
  movements: CASH_MOVEMENTS_FIXTURE,
};

export const CASH_SUMMARY_EMPTY_FIXTURE: CashRegisterSummary = {
  date: FIXED_DATE,
  totalCashIncome: 0,
  totalCardIncome: 0,
  totalMbWayIncome: 0,
  totalBankTransferIncome: 0,
  totalOtherIncome: 0,
  totalIncome: 0,
  totalFloat: 0,
  totalExpense: 0,
  totalWithdrawal: 0,
  expectedCashDrawer: 0,
  movements: [],
};

export const CASH_RECONCILIATION_FIXTURE: CashReconciliationReport = {
  date: FIXED_DATE,
  gabineteSummary: CASH_SUMMARY_FIXTURE,
  xdConnected: true,
  xdTotal: 69.5,
  xdTotalsByMethod: [
    { methodName: 'Dinheiro', total: 24.5 },
    { methodName: 'Multibanco', total: 45 },
  ],
  difference: 0,
  discrepancies: [],
  xdTotalsByEmployee: [
    { employeeId: 1, employeeName: 'Ana Marques', total: 69.5, methodTotals: [] },
  ],
};

export const ARTICLE_FAMILIES_FIXTURE: ArticleFamily[] = [
  {
    id: 'fam-ortopedia',
    version: 1,
    name: 'Ortopedia e Reabilitação',
    parentId: null,
    sortOrder: 1,
    active: true,
    fromXd: false,
  },
  {
    id: 'fam-cremes',
    version: 1,
    name: 'Dermocosmética',
    parentId: null,
    sortOrder: 2,
    active: true,
    fromXd: true,
  },
];

export const ARTICLES_FIXTURE: Article[] = [
  {
    id: 'art-1',
    version: 1,
    code: 'BANDA-01',
    name: 'Banda Elástica de Resistência Média',
    kind: 'Product',
    price: 12.5,
    taxRate: 23,
    familyId: 'fam-ortopedia',
    active: true,
    sellable: true,
    fromXd: false,
  },
  {
    id: 'art-2',
    version: 1,
    code: 'GEL-02',
    name: 'Gel Crioterápico Calmante 250 ml',
    kind: 'Product',
    price: 16.9,
    taxRate: 23,
    familyId: 'fam-cremes',
    active: true,
    sellable: true,
    fromXd: true,
  },
  {
    id: 'art-3',
    version: 1,
    code: 'TAPE-03',
    name: 'Fita Neuromuscular Kinesio 5 m',
    kind: 'Product',
    price: 9.8,
    taxRate: 6,
    familyId: null,
    active: true,
    sellable: true,
    fromXd: false,
  },
];

export const SALES_FIXTURE: Sale[] = [
  {
    id: 'sale-1',
    reference: 'POS-0042',
    patientId: 'pat-1',
    patientName: 'Beatriz Almeida Costa',
    method: 'Card',
    total: 25,
    createdAt: '2026-10-15T09:10:00.000Z',
    voidedAt: null,
    voidReason: null,
    lines: [
      {
        articleId: 'art-1',
        code: 'BANDA-01',
        name: 'Banda Elástica de Resistência Média',
        quantity: 2,
        unitPrice: 12.5,
        taxRate: 23,
        lineTotal: 25,
      },
    ],
  },
];

export const BLIND_CASH_CLOSE_FIXTURE: BlindCashCloseResult = {
  date: FIXED_DATE,
  closedBy: LEADER_USER.id,
  closedAt: '2026-10-15T10:25:00.000Z',
  countedCash: 66,
  countedCard: 45,
  countedMbWay: 0,
  totalCounted: 111,
  expectedCash: 66,
  expectedCard: 45,
  expectedMbWay: 0,
  expectedTotal: 111,
  cashDifference: 0,
  totalDifference: 0,
  status: 'Exato',
  notes: 'Conferência diária sem divergências.',
  reconciliation: CASH_RECONCILIATION_FIXTURE,
};

export const ACTIVITY_REPORT_FIXTURE: ActivityReport = {
  from: '2026-10-01T00:00:00.000Z',
  to: '2026-10-15T23:59:59.000Z',
  totalAppointments: 24,
  completedAppointments: 20,
  cancelledAppointments: 3,
  noShowAppointments: 1,
  totalExpectedRevenue: 1120,
  totalCompletedRevenue: 940,
  attendanceRatePercent: 95.2,
  byPractitioner: [
    {
      practitionerId: 'prac-ana',
      practitionerName: 'Dra. Ana Marques',
      totalAppointments: 14,
      completedAppointments: 12,
      cancelledAppointments: 2,
      noShowAppointments: 0,
      completedRevenue: 580,
      expectedRevenue: 670,
    },
    {
      practitionerId: 'prac-rui',
      practitionerName: 'Dr. Rui Tavares',
      totalAppointments: 10,
      completedAppointments: 8,
      cancelledAppointments: 1,
      noShowAppointments: 1,
      completedRevenue: 360,
      expectedRevenue: 450,
    },
  ],
  byService: [
    {
      serviceId: 'srv-reab',
      serviceName: 'Fisioterapia Motora',
      totalAppointments: 16,
      completedAppointments: 14,
      completedRevenue: 630,
      expectedRevenue: 720,
    },
    {
      serviceId: 'srv-aval',
      serviceName: 'Avaliação Funcional Inicial',
      totalAppointments: 8,
      completedAppointments: 6,
      completedRevenue: 310,
      expectedRevenue: 400,
    },
  ],
};

export const CREATED_ESTABLISHMENTS_FIXTURE: CreatedEstablishment[] = [
  {
    id: 'est-lisboa',
    organizationId: 'org-tejo',
    name: 'Clínica Tejo · Lisboa',
    timeZone: 'Europe/Lisbon',
    active: true,
    createdAt: '2026-01-10T09:00:00.000Z',
  },
  {
    id: 'est-porto',
    organizationId: 'org-tejo',
    name: 'Clínica Tejo · Porto',
    timeZone: 'Europe/Lisbon',
    active: true,
    createdAt: '2026-03-15T09:00:00.000Z',
  },
];

export const TEAM_MEMBERS_FIXTURE: TeamMember[] = [
  {
    id: 'staff-ana',
    userId: LEADER_USER.id,
    name: 'Ana Marques',
    username: 'ana.marques',
    email: 'ana.marques@clinicatejo.pt',
    emailConfirmed: true,
    active: true,
    transferBufferMinutes: 30,
    version: 1,
    permissions: ['Agenda.Team'],
    assignments: [
      {
        establishmentId: 'est-lisboa',
        establishmentName: 'Clínica Tejo · Lisboa',
        role: 'Practitioner',
        active: true,
        practitionerId: 'prac-ana',
        version: 1,
      },
    ],
  },
  {
    id: 'staff-rui',
    userId: PRACTITIONER_USER.id,
    name: 'Dr. Rui Tavares',
    username: 'rui.tavares',
    email: 'rui.tavares@clinicatejo.pt',
    emailConfirmed: true,
    active: true,
    transferBufferMinutes: 15,
    version: 1,
    permissions: [],
    assignments: [
      {
        establishmentId: 'est-lisboa',
        establishmentName: 'Clínica Tejo · Lisboa',
        role: 'Practitioner',
        active: true,
        practitionerId: 'prac-rui',
        version: 1,
      },
    ],
  },
  {
    id: 'staff-carla',
    userId: RECEPTION_USER.id,
    name: 'Carla Sousa',
    username: 'carla.sousa',
    email: 'carla.sousa@clinicatejo.pt',
    emailConfirmed: false,
    active: true,
    transferBufferMinutes: 0,
    version: 1,
    permissions: ['Agenda.Team'],
    assignments: [
      {
        establishmentId: 'est-lisboa',
        establishmentName: 'Clínica Tejo · Lisboa',
        role: 'Reception',
        active: true,
        practitionerId: null,
        version: 1,
      },
    ],
  },
];

export const AGENDA_PROFILES_FIXTURE: AgendaProfile[] = [
  {
    id: 'prac-ana',
    name: 'Dra. Ana Marques',
    active: true,
    staffMemberId: 'staff-ana',
    staffMemberName: 'Ana Marques',
    appointments: 14,
    upcomingAppointments: 3,
  },
  {
    id: 'prac-rui',
    name: 'Dr. Rui Tavares',
    active: true,
    staffMemberId: 'staff-rui',
    staffMemberName: 'Dr. Rui Tavares',
    appointments: 10,
    upcomingAppointments: 2,
  },
];

export const AVAILABILITY_FIXTURE: Availability = {
  practitionerId: 'prac-ana',
  timeZone: 'Europe/Lisbon',
  enforced: true,
  windows: [
    { dayOfWeek: 1, startMinute: 540, endMinute: 780 },
    { dayOfWeek: 1, startMinute: 840, endMinute: 1080 },
    { dayOfWeek: 2, startMinute: 540, endMinute: 780 },
    { dayOfWeek: 3, startMinute: 540, endMinute: 780 },
    { dayOfWeek: 4, startMinute: 540, endMinute: 780 },
    { dayOfWeek: 4, startMinute: 840, endMinute: 1080 },
    { dayOfWeek: 5, startMinute: 540, endMinute: 780 },
  ],
  closedDates: ['2026-12-25'],
  version: 1,
};

export interface ModuleFixture {
  code: string;
  name: string;
  dependencies: string[];
  licensed: boolean;
}

export const MODULES_FIXTURE: ModuleFixture[] = [
  { code: 'Core', name: 'Base', dependencies: [], licensed: true },
  { code: 'Communications', name: 'Comunicações', dependencies: ['Core'], licensed: true },
  { code: 'OnlineBooking', name: 'Marcação online', dependencies: ['Core'], licensed: true },
  { code: 'Reports', name: 'Relatórios', dependencies: ['Core'], licensed: true },
  { code: 'XdSync', name: 'Integração XD Software', dependencies: ['Core'], licensed: false },
];

export const ONLINE_BOOKING_SETTINGS_FIXTURE: OnlineBookingSettings = {
  enabled: true,
  slug: 'clinica-tejo',
  minNoticeHours: 2,
  maxDaysAhead: 30,
  serviceIds: ['srv-reab', 'srv-aval', 'srv-dren'],
  intro: 'Escolha o serviço pretendido e consulte a próxima vaga disponível da nossa equipa.',
  privacyNotice: 'Os dados recolhidos destinam-se exclusivamente à confirmação da sua marcação.',
  version: 1,
};

export const ONLINE_BOOKING_PROFILE_FIXTURE: PublicProfile = {
  tagline: 'Fisioterapia e reabilitação personalizada no centro de Lisboa',
  about:
    'Equipa dedicada à avaliação funcional, terapia manual e reabilitação personalizada.\nAtendimento por marcação em ambiente calmo e acessível.',
  addressLine: 'Avenida da Liberdade, 120, 2.º Esq.',
  postalCode: '1250-146',
  city: 'Lisboa',
  phone: '+351 210 000 000',
  email: 'contacto@clinicatejo.pt',
  openingHours: 'Segunda a sexta: 09:00–19:00\nSábado: 09:00–13:00',
  highlights: [
    'Equipa especializada e certificada',
    'Equipamento clínico de última geração',
    'Acesso facilitado e transportes à porta',
  ],
  showServices: true,
  showTeam: true,
  showEquipment: true,
  showContacts: true,
  version: 1,
};

export const PUBLIC_HOME_FIXTURE: PublicHomePage = {
  clinicName: 'Clínica Tejo · Lisboa',
  slug: 'clinica-tejo',
  timeZone: 'Europe/Lisbon',
  tagline: ONLINE_BOOKING_PROFILE_FIXTURE.tagline,
  about: ONLINE_BOOKING_PROFILE_FIXTURE.about,
  intro: ONLINE_BOOKING_SETTINGS_FIXTURE.intro,
  contacts: {
    addressLine: ONLINE_BOOKING_PROFILE_FIXTURE.addressLine,
    postalCode: ONLINE_BOOKING_PROFILE_FIXTURE.postalCode,
    city: ONLINE_BOOKING_PROFILE_FIXTURE.city,
    phone: ONLINE_BOOKING_PROFILE_FIXTURE.phone,
    email: ONLINE_BOOKING_PROFILE_FIXTURE.email,
    openingHours: ONLINE_BOOKING_PROFILE_FIXTURE.openingHours,
  },
  highlights: ONLINE_BOOKING_PROFILE_FIXTURE.highlights,
  services: [
    {
      id: 'srv-reab',
      name: 'Fisioterapia Motora',
      durationMinutes: 45,
      description: 'Sessão individual de reabilitação funcional e terapia manual.',
      category: 'Fisioterapia',
    },
    {
      id: 'srv-aval',
      name: 'Avaliação Funcional Inicial',
      durationMinutes: 60,
      description: 'Diagnóstico detalhado e plano de tratamento personalizado.',
      category: 'Fisioterapia',
    },
    {
      id: 'srv-dren',
      name: 'Terapia Manual Osteopática',
      durationMinutes: 30,
      description: 'Abordagem focada na mobilidade articular e alívio muscular.',
      category: 'Osteopatia',
    },
  ],
  team: [
    {
      id: 'prac-ana',
      name: 'Dra. Ana Marques',
      imageUrl: '/api/public/booking/clinica-tejo/practitioners/prac-ana/photo',
    },
    {
      id: 'prac-rui',
      name: 'Dr. Rui Tavares',
      imageUrl: null,
    },
  ],
  equipment: [
    {
      id: 'eq-laser',
      name: 'Laser Terapêutico L1',
      description: 'Terapia laser de alta precisão para recuperação tecidular.',
    },
  ],
  bookingAvailable: true,
};

export const PUBLIC_HOME_SPARSE_FIXTURE: PublicHomePage = {
  clinicName: 'Clínica Tejo · Essencial',
  slug: 'clinica-tejo',
  timeZone: 'Europe/Lisbon',
  tagline: null,
  about: null,
  intro: 'Escolha o serviço pretendido para marcar online.',
  contacts: null,
  highlights: [],
  services: [
    {
      id: 'srv-aval',
      name: 'Marcação de avaliação',
      durationMinutes: 45,
      description: null,
      category: null,
    },
  ],
  team: [
    { id: 'prac-ana', name: 'Dra. Ana Marques', imageUrl: null },
    { id: 'prac-rui', name: 'Dr. Rui Tavares', imageUrl: null },
  ],
  equipment: [],
  bookingAvailable: true,
};

export const PUBLIC_STORES_FIXTURE: PublicStoreList = {
  stores: [
    {
      slug: 'clinica-tejo',
      name: 'Clínica Tejo · Lisboa',
      addressLine: ONLINE_BOOKING_PROFILE_FIXTURE.addressLine,
      postalCode: ONLINE_BOOKING_PROFILE_FIXTURE.postalCode,
      city: ONLINE_BOOKING_PROFILE_FIXTURE.city,
      phone: ONLINE_BOOKING_PROFILE_FIXTURE.phone,
      coverImageUrl: '/api/public/booking/clinica-tejo/cover',
      bookingEnabled: true,
    },
    {
      slug: 'clinica-tejo-porto',
      name: 'Clínica Tejo · Porto',
      addressLine: 'Rua de Santa Catarina, 210',
      postalCode: '4000-452',
      city: 'Porto',
      phone: '+351 220 000 000',
      coverImageUrl: null,
      bookingEnabled: true,
    },
    {
      slug: 'clinica-tejo-braga',
      name: 'Clínica Tejo · Braga',
      addressLine: null,
      postalCode: null,
      city: 'Braga',
      phone: null,
      coverImageUrl: null,
      bookingEnabled: false,
    },
  ],
};

export const ONLINE_BOOKING_READINESS_FIXTURE: OnlineBookingReadiness = {
  bookablePractitioners: [
    { id: 'prac-ana', name: 'Dra. Ana Marques' },
    { id: 'prac-rui', name: 'Dr. Rui Tavares' },
  ],
  unavailablePractitioners: [],
};

export const PUBLIC_BOOKING_PAGE_FIXTURE: PublicBookingPage = {
  clinicName: 'Clínica Tejo · Lisboa',
  timeZone: 'Europe/Lisbon',
  intro: 'Escolha o serviço pretendido e consulte a próxima vaga disponível da nossa equipa.',
  minNoticeHours: 2,
  maxDaysAhead: 30,
  services: [
    { id: 'srv-reab', name: 'Fisioterapia Motora', durationMinutes: 45 },
    { id: 'srv-aval', name: 'Avaliação Funcional Inicial', durationMinutes: 60 },
    { id: 'srv-dren', name: 'Terapia Manual Osteopática', durationMinutes: 30 },
  ],
  practitioners: [
    {
      id: 'prac-ana',
      name: 'Dra. Ana Marques',
      imageUrl: '/api/public/booking/clinica-tejo/practitioners/prac-ana/photo',
    },
    {
      id: 'prac-rui',
      name: 'Dr. Rui Tavares',
      imageUrl: null,
    },
  ],
  privacyNotice: 'Os dados recolhidos destinam-se exclusivamente à confirmação da sua marcação.',
};

export const PORTAL_REQUESTS_FIXTURE = {
  timeZone: 'Europe/Lisbon',
  items: [
    {
      id: 'portal-request-pending',
      startsAt: '2026-10-16T13:00:00.000Z',
      serviceName: 'Fisioterapia Motora',
      practitionerName: 'Dra. Ana Marques',
      status: 'Pending',
    },
    {
      id: 'portal-request-accepted',
      startsAt: '2026-10-19T09:30:00.000Z',
      serviceName: 'Avaliação Funcional Inicial',
      practitionerName: 'Dr. Rui Tavares',
      status: 'Accepted',
    },
    {
      id: 'portal-request-completed',
      startsAt: '2026-10-12T14:00:00.000Z',
      serviceName: 'Terapia Manual Osteopática',
      practitionerName: 'Dr. Rui Tavares',
      status: 'Completed',
    },
  ],
  hasMore: false,
};

export const PUBLIC_SLOTS_FIXTURE: PublicSlot[] = [
  {
    practitionerId: 'prac-ana',
    practitionerName: 'Dra. Ana Marques',
    startsAt: '2026-10-15T13:00:00.000Z', // 14:00 local
    endsAt: '2026-10-15T13:45:00.000Z',
  },
  {
    practitionerId: 'prac-ana',
    practitionerName: 'Dra. Ana Marques',
    startsAt: '2026-10-15T14:00:00.000Z', // 15:00 local
    endsAt: '2026-10-15T14:45:00.000Z',
  },
  {
    practitionerId: 'prac-rui',
    practitionerName: 'Dr. Rui Tavares',
    startsAt: '2026-10-15T15:00:00.000Z', // 16:00 local
    endsAt: '2026-10-15T15:45:00.000Z',
  },
];

export const SYNTHETIC_PRACTITIONER_SVG = `<svg xmlns="http://www.w3.org/2000/svg" width="480" height="320" viewBox="0 0 480 320">
  <rect width="480" height="320" fill="#e6f0ed"/>
  <circle cx="240" cy="128" r="54" fill="#244f46"/>
  <path d="M148 288c0-50 42-86 92-86s92 36 92 86" fill="#244f46"/>
</svg>`;

export const APPOINTMENT_DETAILS_FIXTURE: AppointmentDetails = {
  appointment: APPOINTMENTS_FIXTURE[0],
  contact: {
    phone: '+351912345678',
    email: 'beatriz.costa@exemplo.pt',
  },
  payment: CASH_MOVEMENTS_FIXTURE[1],
  xd: {
    status: 'Linked',
    customer: {
      id: 101,
      key: 'CLI-101',
      name: 'Beatriz Almeida Costa',
      taxNumber: '234567890',
      email: 'beatriz.costa@exemplo.pt',
      phone: '+351912345678',
      inactive: false,
    },
    lastVerifiedAt: FIXED_NOW,
  },
};

export function pagedResult<T>(items: T[], pageSize = 10): PagedResult<T> {
  return {
    items,
    page: 1,
    pageSize,
    totalCount: items.length,
    totalPages: Math.max(1, Math.ceil(items.length / pageSize)),
  };
}
