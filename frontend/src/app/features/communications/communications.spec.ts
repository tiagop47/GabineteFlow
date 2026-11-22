import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { Communications, MessageTemplate } from './communications';

const template: MessageTemplate = {
  id: 't1',
  name: 'Lembrete',
  channel: 'sms',
  subject: null,
  active: true,
  version: 2,
  updatedAt: '2026-10-18T10:00:00Z',
  body: 'Olá {{nome_paciente}}, consulta de {{servico}} às {{hora_consulta}}.',
};

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() =>
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value: vi.fn(),
  }),
);
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

function setup(admin = true) {
  TestBed.configureTestingModule({
    imports: [Communications],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: Session, useValue: { hasModule: () => true, isAdmin: () => admin } },
    ],
  });
  const fixture = TestBed.createComponent(Communications);
  fixture.detectChanges();
  return { fixture, http: TestBed.inject(HttpTestingController) };
}

const settings = {
  saved: false,
  smsEnabled: false,
  emailEnabled: false,
  smsSender: null,
  confirmationTemplateId: null,
  reminderTemplateId: null,
  reminderHoursBefore: 24,
  rescheduleTemplateId: null,
  cancellationTemplateId: null,
  quietHoursStart: null,
  quietHoursEnd: null,
  version: 0,
};

async function load(
  http: HttpTestingController,
  templates: MessageTemplate[],
  nomePaciente: string | null,
  summary: Record<string, unknown> = {},
) {
  http.expectOne('/api/communications/summary').flush({
    mode: 'Off',
    clinicName: 'Sede Lisboa',
    totalPatients: 0,
    patientsWithPhone: 0,
    patientsWithEmail: 0,
    confirmedAppointments: 0,
    attendanceRate: null,
    sendingEnabled: false,
    smsSentMonth: 0,
    emailsSentMonth: 0,
    previewContext: {
      nomePaciente,
      emailPaciente: null,
      telefonePaciente: null,
      servico: null,
      profissional: null,
      nomeGabinete: 'Sede Lisboa',
    },
    ...summary,
  });
  http.expectOne('/api/communications/templates').flush(templates);
  http.expectOne('/api/communications/settings').flush(settings);
  await new Promise((resolve) => setTimeout(resolve));
}

describe('Comunicações: só dados da base de dados', () => {
  it('mostra o aniversário ativo por defeito sem ativar os envios', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    fixture.componentInstance['activeTab'].set('automatic');
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('SMS de aniversário');
    expect(page.textContent).toContain('12:00');
    expect(page.textContent).toContain('28/02');
    expect(
      (page.querySelector('[formControlName="birthdaySmsEnabled"]') as HTMLInputElement).checked,
    ).toBe(true);
    expect(fixture.componentInstance['settingsForm'].controls.smsEnabled.value).toBe(false);
    http.verify();
  });
  it('sem registos não mostra exemplos inventados e indica que o envio está desligado', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Ainda não há modelos');
    expect(page.textContent).toContain('Desligado');
    expect(page.textContent).toContain('Os envios estão em pausa');
    for (const tab of ['Modelos de mensagem', 'Envios automáticos', 'Histórico de envios'])
      expect(page.textContent).toContain(tab);
    for (const invented of [
      'maria.silva',
      'gf.link',
      'Amanhã',
      '09:41',
      'Templates',
      'Anti-No-Show',
    ])
      expect(page.textContent).not.toContain(invented);
  });

  it('mostra a disponibilidade dos canais sem expor detalhes técnicos da plataforma', async () => {
    const { fixture, http } = setup();
    await load(http, [], null, {
      mode: 'Sandbox',
      sendingEnabled: true,
      channels: [
        { channel: 'sms', ready: true, missing: [] },
        {
          channel: 'email',
          ready: false,
          missing: ['Credenciais Mailgun (Mailgun__ApiKey, Mailgun__Domain)'],
        },
      ],
    });
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Teste (sandbox)');
    expect(page.textContent).toContain('só os destinatários autorizados');
    expect(page.querySelector('[data-channel="sms"]')!.textContent).toContain('Pronto');
    const email = page.querySelector('[data-channel="email"]')!.textContent!;
    expect(email).toContain('A aguardar ativação');
    expect(email).toContain('equipa da plataforma');
    expect(page.textContent).not.toContain('Mailgun');
    expect(page.textContent).not.toContain('ApiKey');
  });

  it('a pré-visualização usa dados reais e deixa visíveis as variáveis sem valor', async () => {
    const { fixture, http } = setup();
    await load(http, [template], 'Ana Costa');
    fixture.detectChanges();
    const preview = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('section'),
      (section) => section.textContent!,
    ).find((text) => text.includes('Olá'))!;
    expect(preview).toContain('Olá Ana Costa');
    expect(preview).toContain('{{servico}}');
    expect(preview).toContain('{{hora_consulta}}');
  });

  it('guardar envia o modelo para a API com a versão carregada', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const component = fixture.componentInstance;
    component['form'].controls.body.setValue('Texto novo');
    const saving = component['save']();
    const request = http.expectOne('/api/communications/templates/t1');
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toMatchObject({ body: 'Texto novo', version: 2, subject: null });
    request.flush({ ...template, body: 'Texto novo', version: 3 });
    await saving;
    expect(component['templates']()[0].version).toBe(3);
    http.verify();
  });

  it('não-administradores não veem ações de edição', async () => {
    const { fixture, http } = setup(false);
    await load(http, [template], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).not.toContain('Guardar modelo');
    expect(page.textContent).not.toContain('Novo modelo');
  });

  it('as definições de envio automático vão para a API com a versão carregada e sem campos vazios', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const component = fixture.componentInstance;
    component['settingsForm'].patchValue({
      smsEnabled: true,
      smsSender: 'ClinicaSol',
      reminderTemplateId: 't1',
      reminderHoursBefore: 12,
    });
    expect(component['eventTemplates']().map((t: MessageTemplate) => t.id)).toEqual(['t1']);
    const saving = component['saveSettings']();
    const request = http.expectOne('/api/communications/settings');
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toMatchObject({
      smsEnabled: true,
      smsSender: 'ClinicaSol',
      reminderTemplateId: 't1',
      confirmationTemplateId: null,
      quietHoursStart: null,
      reminderHoursBefore: 12,
      version: 0,
    });
    request.flush({
      ...settings,
      saved: true,
      smsEnabled: true,
      smsSender: 'ClinicaSol',
      reminderTemplateId: 't1',
      reminderHoursBefore: 12,
      version: 2,
    });
    await saving;
    expect(component['settings']()?.version).toBe(2);
    http.verify();
  });
});
describe('Comunicações: falha de leitura', () => {
  it('permite repetir só a leitura dos modelos e distingue erro de lista vazia', async () => {
    const { fixture, http } = setup();
    const summaryRequest = http.expectOne('/api/communications/summary');
    http.expectOne('/api/communications/settings').flush(settings);
    http
      .expectOne('/api/communications/templates')
      .flush({ title: 'Indisponível' }, { status: 503, statusText: 'Service Unavailable' });
    await Promise.resolve();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    expect(page.textContent).toContain('Não foi possível carregar os modelos');
    expect(page.textContent).not.toContain('Ainda não há modelos');
    expect(page.querySelector('nav')?.textContent).toContain('Histórico de envios');
    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Tentar novamente'))!
      .click();
    http.expectOne('/api/communications/templates').flush([template]);
    await Promise.resolve();
    fixture.detectChanges();

    expect(page.textContent).toContain('Lembrete');
    expect(page.textContent).not.toContain('Tentar novamente');
    expect(page.textContent).toContain('A carregar o estado dos envios');
    http.expectNone('/api/communications/settings');
    http.expectNone('/api/communications/logs');

    summaryRequest.flush({}, { status: 503, statusText: 'Service Unavailable' });
    await Promise.resolve();
    fixture.detectChanges();
    expect(page.textContent).toContain('Não foi possível confirmar o estado dos envios');
    expect(page.textContent).toContain('Lembrete');
    http.verify();
  });

  it('carrega o histórico só ao abrir o separador e repete a leitura sem tocar nos modelos', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(page.querySelectorAll('button')).find((item) =>
        item.textContent?.includes(label),
      )!;

    expect(page.textContent).toContain('Lembrete');
    http.expectNone('/api/communications/logs');

    button('Histórico de envios').click();
    fixture.detectChanges();
    expect(page.textContent).toContain('A carregar o histórico de envios');
    const logs = http.expectOne('/api/communications/logs');
    button('Modelos de mensagem').click();
    fixture.detectChanges();
    expect(page.textContent).toContain('Lembrete');
    logs.flush({}, { status: 503, statusText: 'Service Unavailable' });
    await Promise.resolve();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('Não foi possível carregar o histórico');

    button('Histórico de envios').click();
    fixture.detectChanges();
    expect(page.textContent).toContain('Não foi possível carregar o histórico de envios');
    expect(page.textContent).not.toContain('Sem envios registados');
    button('Tentar novamente').click();
    http.expectOne('/api/communications/logs').flush([]);
    await Promise.resolve();
    fixture.detectChanges();
    expect(page.textContent).toContain('Sem envios registados');
    http.verify();
  });
});

describe('Comunicações: trabalho por guardar', () => {
  it('não troca de modelo com alterações por guardar sem confirmar', async () => {
    const { fixture, http } = setup();
    await load(http, [template, { ...template, id: 't2', name: 'Confirmação' }], 'Maria');
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const body = () => page.querySelector('[formControlName="body"]') as HTMLTextAreaElement;

    body().value = 'Texto em curso';
    body().dispatchEvent(new Event('input'));
    fixture.detectChanges();

    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Confirmação'))!
      .click();
    fixture.detectChanges();

    expect(page.textContent).toContain('alterações por guardar');
    expect(body().value).toBe('Texto em curso');

    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Descartar e trocar'))!
      .click();
    fixture.detectChanges();

    expect(page.textContent).not.toContain('alterações por guardar');
    expect(body().value).toContain('{{nome_paciente}}');
    expect(fixture.componentInstance['editing']()?.id).toBe('t2');
    http.verify();
  });

  it('troca de modelo sem diálogo quando nada foi escrito', async () => {
    const { fixture, http } = setup();
    await load(http, [template, { ...template, id: 't2', name: 'Confirmação' }], 'Maria');
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Confirmação'))!
      .click();
    fixture.detectChanges();

    expect(page.textContent).not.toContain('alterações por guardar');
    expect(fixture.componentInstance['editing']()?.id).toBe('t2');
    http.verify();
  });
});

describe('Comunicações: proteção contra submissão dupla e recuperação de 412', () => {
  it('ignora chamadas síncronas duplicadas em save() e saveSettings() enquanto aguarda resposta', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    const component = fixture.componentInstance;

    component['form'].patchValue({ name: 'Novo', channel: 'sms', body: 'Olá' });
    const firstSave = component['save']();
    const secondSave = component['save']();
    const post = http.expectOne('/api/communications/templates');
    post.flush({ ...template, id: 't-new', name: 'Novo', body: 'Olá', version: 1 });
    await Promise.all([firstSave, secondSave]);

    component['settingsForm'].patchValue({ smsEnabled: true, smsSender: 'ClinicaSol' });
    const firstSettings = component['saveSettings']();
    const secondSettings = component['saveSettings']();
    const put = http.expectOne('/api/communications/settings');
    put.flush({ ...settings, saved: true, smsEnabled: true, smsSender: 'ClinicaSol', version: 1 });
    await Promise.all([firstSettings, secondSettings]);
    http.verify();
  });

  it('reutiliza a chave de criação após falha e gera outra para um novo modelo', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    const component = fixture.componentInstance;
    const url = '/api/communications/templates';
    component['form'].patchValue({ name: 'Novo', body: 'Olá' });

    const first = component['save']();
    const original = http.expectOne(url);
    const key = original.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    original.error(new ProgressEvent('network error'));
    await first;

    const retry = component['save']();
    const repeated = http.expectOne(url);
    expect(repeated.request.headers.get('Idempotency-Key')).toBe(key);
    repeated.flush({ ...template, id: 'novo', name: 'Novo', body: 'Olá' });
    await retry;

    component['edit'](null);
    component['form'].patchValue({ name: 'Outro', body: 'Olá' });
    const next = component['save']();
    const nextRequest = http.expectOne(url);
    expect(nextRequest.request.headers.get('Idempotency-Key')).not.toBe(key);
    nextRequest.flush({ ...template, id: 'outro', name: 'Outro' });
    await next;
    http.verify();
  });

  it('oferece Atualizar dados após 412 em modelos e definições e carrega a nova versão', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const component = fixture.componentInstance;
    const page = fixture.nativeElement as HTMLElement;

    component['form'].controls.body.setValue('Alterado localmente');
    const savePromise = component['save']();
    http
      .expectOne('/api/communications/templates/t1')
      .flush({}, { status: 412, statusText: 'Precondition Failed' });
    await savePromise;
    fixture.detectChanges();

    expect(page.textContent).toContain('substitui as alterações por guardar');
    const reloadBtn = Array.from(page.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Atualizar dados'),
    )!;
    expect(reloadBtn).toBeDefined();
    reloadBtn.click();
    http
      .expectOne('/api/communications/templates')
      .flush([{ ...template, body: 'Versão recente', version: 5 }]);
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(component['editing']()?.version).toBe(5);

    component['activeTab'].set('automatic');
    fixture.detectChanges();
    const settingsPromise = component['saveSettings']();
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 412, statusText: 'Precondition Failed' });
    await settingsPromise;
    fixture.detectChanges();

    const reloadSettingsBtn = Array.from(page.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Atualizar dados'),
    )!;
    expect(reloadSettingsBtn).toBeDefined();
    reloadSettingsBtn.click();
    http.expectOne('/api/communications/settings').flush({ ...settings, version: 4 });
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(component['settings']()?.version).toBe(4);
    http.verify();
  });
});
