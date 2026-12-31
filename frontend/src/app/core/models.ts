export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface User {
  id: string;
  name: string;
  roles: string[];
  clinicId: string;
  clinicName: string;
  timeZone: string;
  activeModules?: string[];
  organizationId?: string;
  organizationRole?: 'Leader' | 'Member';
  capabilities?: string[];
  staffMemberId?: string | null;
  practitionerId?: string | null;
  staffProfileRequired?: boolean;
  /** Set after someone else reset the password: only the password change is reachable until done. */
  mustChangePassword?: boolean;
  hasSigningPin?: boolean;
  /** Platform support configured in the Admin; sent only to the company leader and gabinete managers. */
  supportContact?: SupportContact | null;
}
/** Phones are E.164; every field except the name is optional. */
export interface SupportContact {
  displayName: string;
  phone?: string | null;
  whatsapp?: string | null;
  email?: string | null;
  schedule?: string | null;
}
export interface CatalogType {
  id: string;
  kind: 'Service' | 'Practitioner';
  name: string;
  active?: boolean;
  version: number;
}
export interface Workspace {
  id: string;
  name: string;
  timeZone: string;
  ticketWidthMm?: number;
  version?: number;
  /** Public booking slug when online booking is enabled for this clinic; null otherwise. */
  publicBookingSlug?: string | null;
}
export interface Patient {
  version?: number;
  isAnonymized?: boolean;
  isArchived?: boolean;
  id: string;
  organizationId?: string;
  name: string;
  email: string | null;
  phone: string | null;
  taxNumber: string | null;
  birthDate?: string | null;
  birthDateReadOnly?: boolean;
  active: boolean;
}
export interface PatientAppointmentHistoryItem {
  clinicId: string;
  clinicName: string;
  appointment: Appointment;
}
/** Physical resource of the clinic; a service may require one specific machine. */
export interface Equipment {
  id: string;
  name: string;
  active: boolean;
  /** Only meaningful while active; the API rejects active=false with inMaintenance=true. */
  inMaintenance?: boolean;
  published?: boolean;
  publicDescription?: string | null;
  cleanupMinutes?: number;
  hasPublishedPhoto?: boolean;
  version: number;
}
export type EquipmentBoardStatus = 'Free' | 'InSession' | 'Cleaning' | 'Maintenance' | 'Inactive';
export interface EquipmentBoardSession {
  /** Null for colleagues' sessions an employee only sees as occupation. */
  appointmentId: string | null;
  startsAtUtc: string;
  endsAtUtc: string;
  busyUntilUtc: string;
  /** Null when the employee may not see this colleague's client. */
  patientName: string | null;
  /** Null together with appointmentId when the session is occupation only. */
  serviceName: string | null;
  durationMinutes: number;
  status: 'Scheduled' | 'Confirmed' | 'Completed' | 'Cancelled' | 'NoShow';
}
export interface EquipmentBoardItem {
  id: string;
  name: string;
  imageUrl: string | null;
  active: boolean;
  inMaintenance: boolean;
  cleanupMinutes: number;
  status: EquipmentBoardStatus;
  currentEndsAtUtc: string | null;
  busyUntilUtc: string | null;
  nextFreeStartsAtUtc: string | null;
  nextFreeServiceId: string | null;
  nextFreeServiceName: string | null;
  nextFreeDurationMinutes: number | null;
  nextFreePractitionerId: string | null;
  sessions: EquipmentBoardSession[];
}
export interface EquipmentBoard {
  date: string;
  timeZone: string;
  nowUtc: string;
  items: EquipmentBoardItem[];
}
export type EquipmentUtilizationPeriod = '7d' | '30d' | 'month';
export interface EquipmentUtilizationItem {
  id: string;
  name: string;
  active: boolean;
  inMaintenance: boolean;
  published: boolean;
  publicDescription: string | null;
  version: number;
  completedSessions: number;
  scheduledSessions: number;
  bookedHours: number;
  availableHours: number;
  utilizationPercent: number | null;
  nextAppointmentStartsAtUtc: string | null;
  futureScheduledCount: number;
  cleanupMinutes?: number;
}
export interface EquipmentUtilizationReport {
  period: EquipmentUtilizationPeriod;
  fromDate: string;
  toDate: string;
  timeZone: string;
  items: EquipmentUtilizationItem[];
}
export interface Service {
  version?: number;
  typeId?: string | null;
  equipmentId?: string | null;
  occupiesPractitioner?: boolean;
  description?: string | null;
  id: string;
  name: string;
  durationMinutes: number;
  price: number;
  active: boolean;
}
export interface Practitioner {
  version?: number;
  typeId?: string | null;
  id: string;
  name: string;
  active: boolean;
  /** Agenda board only: false when no team member owns this profile (old profile with appointments). */
  linked?: boolean;
}
export type Status = 'Scheduled' | 'Confirmed' | 'Completed' | 'Cancelled' | 'NoShow';
export const STATUS_LABELS: Record<Status, string> = {
  Scheduled: 'Agendada',
  Confirmed: 'Confirmada',
  Completed: 'Concluída',
  Cancelled: 'Cancelada',
  NoShow: 'Falta',
};
export interface AppointmentNotice {
  channel: 'sms' | 'email' | null;
  status: 'scheduled' | 'none';
  reason?: string | null;
}
export interface Appointment {
  id: string;
  patientId: string;
  patientName: string;
  serviceId: string;
  serviceName: string;
  practitionerId: string;
  practitionerName: string;
  startsAt: string;
  endsAt: string;
  expectedPrice?: number;
  status: Status;
  version: number;
  administrativeNotes?: string | null;
  confirmationToken?: string | null;
  rescheduleRequestedAt?: string | null;
  rescheduleRequestNote?: string | null;
  attendance?: 'Expected' | 'Arrived' | 'InService';
  patientPhone?: string | null;
  /** 'Online' when it came from the public booking page. */
  origin?: 'Staff' | 'Online';
  /** Online request holding its slot until the reception accepts or declines it. */
  pendingApproval?: boolean;
  clinicalAccessAuthorized?: boolean;
  paymentRecorded?: boolean;
  /** Automatic notification outcome returned by cancel and reschedule operations. */
  notice?: AppointmentNotice | null;
}
export interface TeamAgenda {
  resources: Practitioner[];
  appointments: Appointment[];
}
export type TodayAttentionKind =
  | 'online-requests'
  | 'appointments-to-confirm'
  | 'communication-problems'
  | 'xd-contacts'
  | 'cash-not-open';
export interface TodayAttention {
  kind: TodayAttentionKind;
  count: number;
}
export type TodayAppointment = Pick<
  Appointment,
  | 'id'
  | 'patientName'
  | 'serviceName'
  | 'practitionerId'
  | 'practitionerName'
  | 'startsAt'
  | 'endsAt'
  | 'status'
> & {
  /** Always sent by GET /api/today, same values as the Agenda. */
  attendance: NonNullable<Appointment['attendance']>;
  /** Non-clinical pre-intake indicators; hasPreIntake wins when both arrive. */
  hasPreIntake?: boolean;
  preIntakePending?: boolean;
};
export interface TodayExpiringPackItem {
  packId: string;
  patientId: string;
  patientName: string;
  remainingSessions: number;
  expiresAt: string;
  emailFailed: boolean;
}
export interface TodayExpiringPacks {
  count: number;
  items: TodayExpiringPackItem[];
}
export interface TodayAgenda {
  total: number;
  pendingConfirmation: number;
  confirmed: number;
  completed: number;
  remaining: number;
  appointments: TodayAppointment[];
}
export interface TodayView {
  date: string;
  timeZone: string;
  now: string;
  agenda: TodayAgenda;
  attention: TodayAttention[];
  /** Session packs expiring within the clinic window; null for profiles without access. */
  expiringPacks?: TodayExpiringPacks | null;
}
export interface AppointmentDetails {
  appointment: Appointment;
  contact?: { phone: string | null; email: string | null } | null;
  payment?: CashMovement | null;
  xd: { status: string; customer: XdCustomer | null; lastVerifiedAt: string | null };
}
export interface XdCustomer {
  id: number;
  key: string;
  name: string;
  taxNumber: string | null;
  email: string | null;
  phone: string | null;
  inactive: boolean;
}
export interface Capabilities {
  configured: boolean;
  customerRead: boolean;
  customerWrite: boolean;
  documents: boolean;
  pdf: boolean;
}
export interface Booking {
  patientId: string;
  serviceId: string;
  practitionerId: string;
  startsAt: string;
  durationMinutes: number;
  expectedPrice: number;
  administrativeNotes: string | null;
}

export type AppointmentSeriesSlotStatus = 'Available' | 'Warning' | 'Conflict';
export interface AppointmentSeriesSlotPreview {
  index: number;
  startsAt: string;
  endsAt: string;
  status: AppointmentSeriesSlotStatus;
  reason: string | null;
}
export interface AppointmentSeriesPreview {
  durationMinutes: number;
  expectedPrice: number;
  canCommit: boolean;
  slots: AppointmentSeriesSlotPreview[];
}
export interface PreviewAppointmentSeries {
  patientId: string;
  serviceId: string;
  practitionerId: string;
  startsAt: string[];
  durationMinutes?: number | null;
}
export interface ScheduleAppointmentSeries extends PreviewAppointmentSeries {
  expectedPrice?: number | null;
  administrativeNotes?: string | null;
}
export interface ScheduleAppointmentSeriesResponse {
  appointments: Appointment[];
  replayed: boolean;
}

export type PaymentMethod = 'Cash' | 'Card' | 'MbWay' | 'BankTransfer' | 'Other';
export const PAYMENT_METHOD_LABELS: Record<PaymentMethod, string> = {
  Cash: 'Numerário',
  Card: 'Multibanco / Cartão',
  MbWay: 'MB Way',
  BankTransfer: 'Transferência Bancária',
  Other: 'Outro',
};

export const PAYMENT_METHOD_OPTIONS: { value: PaymentMethod; label: string }[] = [
  { value: 'Cash', label: 'Numerário' },
  { value: 'Card', label: 'Multibanco / Cartão' },
  { value: 'MbWay', label: 'MB WAY' },
  { value: 'BankTransfer', label: 'Transferência Bancária' },
  { value: 'Other', label: 'Outro' },
];

export interface CommunicationsHealth {
  mode: string;
  sendingEnabled: boolean;
  smsCredits?: number | null;
  smsCreditsReadAt?: string | null;
  lowCreditsThreshold: number;
  overdueMessages: number;
  unknownMessages: number;
  failedLast24Hours: number;
  recentFailures: { reason: string; count: number }[];
  warnings: string[];
}

export interface CashOpeningStatus {
  date: string;
  currentDate?: string | null;
  opened: boolean;
  openedAmount?: number | null;
  suggestedAmount?: number | null;
  difference?: number | null;
  lastCloseDate?: string | null;
  movementsSinceLastClose: boolean;
}

export type ArticleKind = 'Product' | 'Service';

export interface ArticleFamily {
  id: string;
  version: number;
  name: string;
  parentId?: string | null;
  sortOrder: number;
  active: boolean;
  fromXd: boolean;
}

export interface Article {
  id: string;
  version: number;
  code?: string | null;
  name: string;
  kind: ArticleKind;
  price: number;
  taxRate: number;
  familyId?: string | null;
  active: boolean;
  sellable: boolean;
  fromXd: boolean;
}

export type SaveArticle = Pick<
  Article,
  'name' | 'code' | 'kind' | 'price' | 'taxRate' | 'familyId'
>;

export interface XdArticleImportResult {
  importedArticles: number;
  updatedArticles: number;
  importedFamilies: number;
  updatedFamilies: number;
  skipped: number;
}

export interface CreateSale {
  method: PaymentMethod;
  patientId: string | null;
  items: { articleId: string; quantity: number }[];
}

export interface SaleLine {
  articleId: string;
  code?: string | null;
  name: string;
  quantity: number;
  unitPrice: number;
  taxRate: number;
  lineTotal: number;
}

export interface Sale {
  id: string;
  reference: string;
  patientId?: string | null;
  patientName?: string | null;
  method: PaymentMethod;
  total: number;
  createdAt: string;
  voidedAt?: string | null;
  voidReason?: string | null;
  lines: SaleLine[];
}

export type CashMovementType = 'Income' | 'Expense' | 'Float' | 'Withdrawal';
export const CASH_MOVEMENT_TYPE_LABELS: Record<CashMovementType, string> = {
  Income: 'Entrada / Recebimento',
  Expense: 'Saída / Despesa',
  Float: 'Fundo de maneio',
  Withdrawal: 'Sangria / Retirada',
};

export const CASH_MOVEMENT_TYPE_OPTIONS: { value: CashMovementType; label: string }[] = [
  { value: 'Income', label: 'Entrada / Recebimento' },
  { value: 'Expense', label: 'Saída / Despesa' },
  { value: 'Float', label: 'Fundo de maneio' },
  { value: 'Withdrawal', label: 'Sangria / Retirada' },
];

export interface CreateCashMovement {
  appointmentId?: string | null;
  patientId?: string | null;
  type: CashMovementType;
  method: PaymentMethod;
  amount: number;
  description: string;
}

export interface CashMovement {
  id: string;
  appointmentId: string | null;
  patientId: string | null;
  patientName: string | null;
  type: CashMovementType;
  method: PaymentMethod;
  amount: number;
  description: string;
  createdAt: string;
  createdBy: string;
  saleId?: string | null;
  cashDate?: string | null;
  notice?: string | null;
}

export type CashMovementView = CashMovement;

export interface CashRegisterSummary {
  date: string;
  totalCashIncome: number;
  totalCardIncome: number;
  totalMbWayIncome: number;
  totalBankTransferIncome: number;
  totalOtherIncome: number;
  totalIncome: number;
  totalFloat: number;
  totalExpense: number;
  totalWithdrawal: number;
  expectedCashDrawer: number;
  movements: CashMovement[];
}

export interface XdMethodTotal {
  methodName: string;
  total: number;
}

export interface XdEmployeeDailyTotal {
  employeeId: number;
  employeeName: string;
  total: number;
  methodTotals: XdMethodTotal[];
}

export interface CashReconciliationReport {
  date: string;
  gabineteSummary: CashRegisterSummary;
  xdConnected: boolean;
  xdTotal: number;
  xdTotalsByMethod: XdMethodTotal[];
  difference: number;
  discrepancies: string[];
  xdTotalsByEmployee?: XdEmployeeDailyTotal[];
}

export interface XdSyncResult {
  imported: number;
  totalExisting: number;
  totalXd: number;
  linked: number;
  needsReview: number;
  withoutMobile: number;
  contactsUpdated: number;
  contactsWritten: number;
  contactIssues: number;
}
export interface XdSyncPreview {
  toImport: number;
  toLink: number;
  needsReview: number;
  alreadyLinked: number;
  totalXd: number;
  withoutMobile: number;
  appOnly: number;
  contactsToUpdate: number;
  contactsToWrite: number;
  contactWriteEnabled: boolean;
  planToken: string;
}
export interface XdContactIssue {
  id: string;
  patientId: string;
  patientName: string;
  field: 'Phone' | 'Email';
  issue: 'Conflict' | 'WriteLost' | 'NotWritable';
  appValue: string | null;
  xdValue: string | null;
  version?: number;
}

export interface BlindCashCloseRequest {
  date: string;
  countedCash: number;
  countedCard: number;
  countedMbWay: number;
  notes?: string;
}

export interface BlindCashCloseResult {
  date: string;
  closedBy: string;
  closedAt: string;
  countedCash: number;
  countedCard: number;
  countedMbWay: number;
  totalCounted: number;
  expectedCash: number;
  expectedCard: number;
  expectedMbWay: number;
  expectedTotal: number;
  cashDifference: number;
  totalDifference: number;
  status: 'Exato' | 'Quebra' | 'Sobra' | 'Divergente';
  notes?: string;
  reconciliation: CashReconciliationReport;
}

export interface PractitionerActivity {
  practitionerId: string;
  practitionerName: string;
  totalAppointments: number;
  completedAppointments: number;
  cancelledAppointments: number;
  noShowAppointments: number;
  completedRevenue: number;
  expectedRevenue: number;
}

export interface ServiceActivity {
  serviceId: string;
  serviceName: string;
  totalAppointments: number;
  completedAppointments: number;
  completedRevenue: number;
  expectedRevenue: number;
}

export interface ActivityReport {
  from: string;
  to: string;
  totalAppointments: number;
  completedAppointments: number;
  cancelledAppointments: number;
  noShowAppointments: number;
  totalExpectedRevenue: number;
  totalCompletedRevenue: number;
  attendanceRatePercent: number;
  byPractitioner: PractitionerActivity[];
  byService: ServiceActivity[];
}

export interface DailySummaryRevenue {
  articles: number;
  sessions: number;
  other: number;
  total: number;
}

export interface DailySummarySessions {
  individual: number;
  pack: number;
  total: number;
}

export interface DailySummaryLine {
  description: string;
  quantity: number;
  amount: number;
}

export interface DailySummaryClient {
  patientId: string | null;
  patientName: string;
  lines: DailySummaryLine[];
  total: number;
}

export interface DailySummaryReport {
  date: string;
  revenue: DailySummaryRevenue;
  sessions: DailySummarySessions;
  byClient: DailySummaryClient[];
}

export type ClinicalRecordType = 'Consultation' | 'Evolution' | 'Anamnesis' | 'TreatmentPlan';

export const CLINICAL_RECORD_TYPE_LABELS: Record<ClinicalRecordType, string> = {
  Consultation: 'Consulta',
  Evolution: 'Evolução',
  Anamnesis: 'Anamnese',
  TreatmentPlan: 'Plano de Tratamento',
};

export interface ClinicalRecord {
  version: number;
  id: string;
  patientId: string;
  appointmentId?: string | null;
  practitionerId: string;
  practitionerName: string;
  type: ClinicalRecordType;
  title: string;
  notes: string;
  diagnosis?: string | null;
  prescription?: string | null;
  isConfidential: boolean;
  recordedAt: string;
  createdAt: string;
  updatedAt?: string | null;
}

export interface CreateClinicalRecord {
  appointmentId?: string | null;
  practitionerId: string;
  type: ClinicalRecordType;
  title: string;
  notes: string;
  diagnosis?: string | null;
  prescription?: string | null;
  isConfidential?: boolean;
  recordedAt?: string | null;
}

export interface UpdateClinicalRecord {
  version: number;
  type: ClinicalRecordType;
  title: string;
  notes: string;
  diagnosis?: string | null;
  prescription?: string | null;
  isConfidential?: boolean;
}
