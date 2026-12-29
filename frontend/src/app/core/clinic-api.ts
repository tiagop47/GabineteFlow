import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { map } from 'rxjs';
import { longReadContext } from './http-timeout';
import {
  CatalogType,
  Equipment,
  EquipmentBoard,
  EquipmentUtilizationPeriod,
  EquipmentUtilizationReport,
  CashOpeningStatus,
  CommunicationsHealth,
  Article,
  ArticleFamily,
  CreateSale,
  Sale,
  SaveArticle,
  XdArticleImportResult,
  Appointment,
  AppointmentDetails,
  Booking,
  Capabilities,
  Patient,
  Practitioner,
  Service,
  Workspace,
  XdCustomer,
  PagedResult,
  CashMovement,
  CashRegisterSummary,
  CashReconciliationReport,
  CreateCashMovement,
  XdSyncResult,
  XdSyncPreview,
  XdContactIssue,
  ActivityReport,
  DailySummaryReport,
  BlindCashCloseRequest,
  BlindCashCloseResult,
  ClinicalRecord,
  CreateClinicalRecord,
  UpdateClinicalRecord,
  PatientAppointmentHistoryItem,
  PreviewAppointmentSeries,
  ScheduleAppointmentSeries,
  ScheduleAppointmentSeriesResponse,
  AppointmentSeriesPreview,
  TeamAgenda,
  TodayView,
} from './models';
@Injectable({ providedIn: 'root' })
export class ClinicApi {
  private readonly http = inject(HttpClient);
  updatePatient(
    patient: Patient,
    value: Pick<Patient, 'name' | 'email' | 'phone' | 'taxNumber' | 'birthDate'>,
  ) {
    return this.http.put<Patient>(`/api/patients/${patient.id}`, {
      ...value,
      version: patient.version,
    });
  }
  setPatientActive(patient: Pick<Patient, 'id' | 'version'>, active: boolean) {
    return this.http.put<Patient>(`/api/patients/${patient.id}/active`, {
      active,
      version: patient.version ?? 1,
    });
  }
  updateService(
    service: Service,
    value: Pick<
      Service,
      | 'name'
      | 'durationMinutes'
      | 'price'
      | 'typeId'
      | 'equipmentId'
      | 'description'
      | 'occupiesPractitioner'
    >,
  ) {
    return this.http.put<Service>(`/api/services/${service.id}`, {
      ...value,
      version: service.version,
    });
  }
  setServiceActive(service: Pick<Service, 'id' | 'version'>, active: boolean) {
    return this.http.put<Service>(`/api/services/${service.id}/active`, {
      active,
      version: service.version ?? 0,
    });
  }
  updatePractitioner(practitioner: Practitioner, value: Pick<Practitioner, 'name' | 'typeId'>) {
    return this.http.put<Practitioner>(`/api/practitioners/${practitioner.id}`, {
      ...value,
      version: practitioner.version,
    });
  }
  equipment() {
    return this.http.get<Equipment[]>('/api/equipment');
  }
  saveEquipment(
    value: {
      name: string;
      active: boolean;
      inMaintenance?: boolean;
      published?: boolean;
      publicDescription?: string | null;
      cleanupMinutes?: number;
    },
    original: Equipment | null,
  ) {
    return original
      ? this.http.put<Equipment>(`/api/equipment/${original.id}`, {
          ...value,
          version: original.version,
        })
      : this.http.post<Equipment>('/api/equipment', {
          name: value.name,
          published: value.published,
          publicDescription: value.publicDescription,
          ...(value.cleanupMinutes !== undefined ? { cleanupMinutes: value.cleanupMinutes } : {}),
          ...(value.inMaintenance !== undefined ? { inMaintenance: value.inMaintenance } : {}),
        });
  }
  equipmentBoard() {
    return this.http.get<EquipmentBoard>('/api/equipment/board');
  }
  equipmentUtilization(period: EquipmentUtilizationPeriod = '30d') {
    return this.http.get<EquipmentUtilizationReport>('/api/equipment/utilization', {
      params: { period },
      context: longReadContext(),
    });
  }
  catalogTypes() {
    return this.http.get<CatalogType[]>('/api/catalog-types');
  }
  saveCatalogType(
    value: { kind: CatalogType['kind']; name: string },
    original: CatalogType | null,
  ) {
    return original
      ? this.http.put<CatalogType>(`/api/catalog-types/${original.id}`, {
          name: value.name,
          version: original.version,
        })
      : this.http.post<CatalogType>('/api/catalog-types', value);
  }
  setCatalogTypeActive(type: Pick<CatalogType, 'id' | 'version'>, active: boolean) {
    return this.http.put<CatalogType>(`/api/catalog-types/${type.id}/active`, {
      active,
      version: type.version,
    });
  }
  patientsPage(query: string, page: number, pageSize: number, archived = false) {
    return this.http.post<PagedResult<Patient>>(
      '/api/patients/search',
      archived ? { query, page, pageSize, archived: true } : { query, page, pageSize },
    );
  }
  servicesPage(
    query: string,
    page: number,
    pageSize: number,
    status: 'all' | 'active' | 'inactive' = 'all',
  ) {
    return this.http.get<PagedResult<Service>>('/api/services/page', {
      params: { query, page, pageSize, status },
    });
  }
  practitionersPage(query: string, page: number, pageSize: number) {
    return this.http.get<PagedResult<Practitioner>>('/api/practitioners/page', {
      params: { query, page, pageSize },
    });
  }
  workspace() {
    return this.http.get<Workspace>('/api/workspace');
  }
  updateWorkspace(
    value: Pick<Workspace, 'name' | 'timeZone' | 'ticketWidthMm'>,
    original: Workspace,
  ) {
    return this.http.put<Workspace>('/api/workspace', {
      ...value,
      originalName: original.name,
      originalTimeZone: original.timeZone,
      originalTicketWidthMm: original.ticketWidthMm ?? 80,
      ...(original.version != null ? { version: original.version } : {}),
    });
  }
  patients(query = '', page = 1) {
    return this.http
      .post<PagedResult<Patient>>('/api/patients/search', { query, page, pageSize: 30 })
      .pipe(map((result) => result.items));
  }
  bookingPatients(query: string) {
    return this.http.post<Patient[]>('/api/appointments/patient-options/search', { query });
  }
  patient(id: string) {
    return this.http.get<Patient>(`/api/patients/${id}`);
  }
  patientAppointmentHistory(patientId: string, page = 1, pageSize = 20) {
    return this.http.get<PagedResult<PatientAppointmentHistoryItem>>(
      `/api/patients/${patientId}/appointments`,
      { params: { page, pageSize } },
    );
  }
  createPatient(patient: Pick<Patient, 'name' | 'email' | 'phone' | 'taxNumber' | 'birthDate'>) {
    return this.http.post<Patient>('/api/patients', patient);
  }
  services() {
    return this.http.get<Service[]>('/api/services');
  }
  practitioners() {
    return this.http.get<Practitioner[]>('/api/practitioners');
  }
  createService(
    service: Pick<
      Service,
      | 'name'
      | 'durationMinutes'
      | 'price'
      | 'typeId'
      | 'equipmentId'
      | 'description'
      | 'occupiesPractitioner'
    >,
  ) {
    return this.http.post<Service>('/api/services', service);
  }
  createPractitioner(name: string, typeId: string | null = null) {
    return this.http.post<Practitioner>('/api/practitioners', { name, typeId });
  }
  appointments(from: string, to: string, patientId?: string) {
    return this.http.get<Appointment[]>('/api/appointments', {
      params: { from, to, ...(patientId ? { patientId } : {}) },
    });
  }
  today() {
    return this.http.get<TodayView>('/api/today');
  }
  teamAgenda(from: string, to: string) {
    return this.http.get<TeamAgenda>('/api/agenda/team', {
      params: { from, to },
      context: longReadContext(),
    });
  }
  attendance(appointment: Appointment, state: 'Expected' | 'Arrived' | 'InService') {
    return this.http.post<Appointment>(
      `/api/appointments/${appointment.id}/attendance`,
      { state },
      {
        headers: { 'If-Match': `"${appointment.version}"` },
      },
    );
  }
  arrival(appointment: Appointment) {
    return this.http.post<Appointment>(
      `/api/appointments/${appointment.id}/arrival`,
      {},
      {
        headers: { 'If-Match': `"${appointment.version}"` },
      },
    );
  }
  appointment(id: string) {
    return this.http.get<AppointmentDetails>(`/api/appointments/${id}`, {
      params: { enrichXd: true },
    });
  }
  authorizeClinicalAccess(appointment: Appointment) {
    return this.http.post<Appointment>(
      `/api/appointments/${appointment.id}/authorize-clinical-access`,
      null,
      { headers: { 'If-Match': `"${appointment.version}"` } },
    );
  }
  settleFreeAppointment(appointment: Appointment) {
    return this.http.post<Appointment>(`/api/appointments/${appointment.id}/settle-free`, null, {
      headers: { 'If-Match': `"${appointment.version}"` },
    });
  }
  book(booking: Booking, key: string) {
    return this.http.post<Appointment>('/api/appointments', booking, {
      headers: { 'Idempotency-Key': key },
    });
  }
  previewAppointmentSeries(body: PreviewAppointmentSeries) {
    return this.http.post<AppointmentSeriesPreview>('/api/appointments/series/preview', body);
  }
  scheduleAppointmentSeries(body: ScheduleAppointmentSeries, key: string) {
    return this.http.post<ScheduleAppointmentSeriesResponse>('/api/appointments/series', body, {
      headers: { 'Idempotency-Key': key },
    });
  }
  transition(appointment: Appointment, action: 'confirm' | 'complete' | 'cancel' | 'no-show') {
    return this.http.post<Appointment>(`/api/appointments/${appointment.id}/${action}`, null, {
      headers: { 'If-Match': `"${appointment.version}"` },
    });
  }
  reschedule(
    appointment: Appointment,
    startsAt: string,
    durationMinutes: number,
    practitionerId?: string | null,
  ) {
    return this.http.post<Appointment>(
      `/api/appointments/${appointment.id}/reschedule`,
      {
        startsAt,
        durationMinutes,
        ...(practitionerId ? { practitionerId } : {}),
      },
      { headers: { 'If-Match': `"${appointment.version}"` } },
    );
  }
  capabilities() {
    return this.http.get<Capabilities>('/api/integrations/xd/capabilities');
  }
  xdCustomers(query: string, afterId = 0) {
    return this.http.get<XdCustomer[]>('/api/integrations/xd/customers', {
      params: { query, afterId },
      context: longReadContext(),
    });
  }
  importPatient(customerId: number) {
    return this.http.post<Patient>('/api/patients/import-from-xd', { customerId });
  }
  syncXdCustomers(planToken: string) {
    return this.http.post<XdSyncResult>('/api/integrations/xd/sync', { planToken });
  }
  xdSyncPreview() {
    return this.http.get<XdSyncPreview>('/api/integrations/xd/sync/preview', {
      context: longReadContext(),
    });
  }
  patientsNotInXd(page: number, pageSize: number) {
    return this.http.get<PagedResult<Patient>>('/api/integrations/xd/patients-not-in-xd', {
      params: { page, pageSize },
    });
  }
  xdContactIssues() {
    return this.http.get<XdContactIssue[]>('/api/integrations/xd/contact-issues');
  }
  resolveXdContactIssue(id: string, useXd: boolean, version?: number) {
    return this.http.post<void>(`/api/integrations/xd/contact-issues/${id}/resolve`, {
      useXd,
      ...(version != null ? { version } : {}),
    });
  }
  articles() {
    return this.http.get<Article[]>('/api/articles');
  }
  articleFamilies() {
    return this.http.get<ArticleFamily[]>('/api/articles/families');
  }
  createArticle(article: SaveArticle) {
    return this.http.post<Article>('/api/articles', article);
  }
  updateArticle(id: string, article: SaveArticle & { version: number }) {
    return this.http.put<Article>(`/api/articles/${id}`, article);
  }
  setArticleActive(id: string, active: boolean, version: number) {
    return this.http.put<Article>(`/api/articles/${id}/active`, { active, version });
  }
  createArticleFamily(family: { name: string; parentId: string | null }) {
    return this.http.post<ArticleFamily>('/api/articles/families', family);
  }
  deactivateArticleFamily(id: string) {
    return this.http.delete<void>(`/api/articles/families/${id}`);
  }
  importXdArticles() {
    return this.http.post<XdArticleImportResult>('/api/articles/import-xd', {});
  }
  sales(date: string) {
    return this.http.get<Sale[]>('/api/sales', { params: { date } });
  }
  voidSale(id: string, reason: string) {
    return this.http.post<Sale>(`/api/sales/${id}/void`, { reason });
  }
  patientSales(patientId: string) {
    return this.http.get<Sale[]>(`/api/sales/by-patient/${patientId}`);
  }
  sell(sale: CreateSale, key: string) {
    return this.http.post<Sale>('/api/sales', sale, { headers: { 'Idempotency-Key': key } });
  }
  saleByKey(key: string) {
    return this.http.get<Sale>(`/api/sales/by-key/${encodeURIComponent(key)}`);
  }
  communicationsHealth() {
    return this.http.get<CommunicationsHealth>('/api/communications/health');
  }
  cashOpening(date?: string) {
    return this.http.get<CashOpeningStatus>('/api/cash-register/opening', {
      params: date ? { date } : {},
    });
  }
  openCashRegister(amount: number, date: string) {
    return this.http.post<CashOpeningStatus>('/api/cash-register/opening', { amount, date });
  }
  addCashMovement(data: CreateCashMovement, key?: string) {
    return this.http.post<CashMovement>(
      '/api/cash-register/movements',
      data,
      key ? { headers: { 'Idempotency-Key': key } } : undefined,
    );
  }
  cashRegisterSummary(date?: string) {
    return this.http.get<CashRegisterSummary>('/api/cash-register/summary', {
      params: date ? { date } : {},
    });
  }
  cashReconciliation(date?: string) {
    return this.http.get<CashReconciliationReport>('/api/cash-register/reconciliation', {
      params: date ? { date } : {},
      context: longReadContext(),
    });
  }
  blindCashClose(request: BlindCashCloseRequest) {
    return this.http.post<BlindCashCloseResult>('/api/reports/blind-close', request);
  }
  cashClosure(date: string) {
    return this.http.get<BlindCashCloseResult | null>(`/api/reports/blind-close/${date}`, {
      context: longReadContext(),
    });
  }
  reopenCashClosure(date: string, reason: string) {
    return this.http.post<void>(`/api/reports/blind-close/${date}/reopen`, { reason });
  }
  activityReport(from: string, to: string) {
    return this.http.get<ActivityReport>('/api/reports/activity', {
      params: { from, to },
      context: longReadContext(),
    });
  }
  dailySummary(date?: string) {
    return this.http.get<DailySummaryReport>('/api/reports/daily-summary', {
      params: date ? { date } : {},
      context: longReadContext(),
    });
  }
  clinicalTimeline(patientId: string) {
    return this.http.get<ClinicalRecord[]>(`/api/patients/${patientId}/clinical-records`);
  }
  addClinicalRecord(patientId: string, record: CreateClinicalRecord, key?: string) {
    return this.http.post<ClinicalRecord>(
      `/api/patients/${patientId}/clinical-records`,
      record,
      key ? { headers: { 'Idempotency-Key': key } } : undefined,
    );
  }
  updateClinicalRecord(patientId: string, recordId: string, record: UpdateClinicalRecord) {
    return this.http.put<ClinicalRecord>(
      `/api/patients/${patientId}/clinical-records/${recordId}`,
      record,
    );
  }
}
