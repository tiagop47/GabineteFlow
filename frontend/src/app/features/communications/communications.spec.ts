import { registerLocaleData } from '@angular/common';
import localePt from '@angular/common/locales/pt';
import { LOCALE_ID, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { Communications, MessageTemplate } from './communications';

registerLocaleData(localePt);

const template: MessageTemplate = {
  id: 't1',
  name: 'Lembrete',
  channel: 'sms',
  subject: null,
  active: true,
  version: 2,
  updatedAt: '2026-10-18T10:00:00Z',
  body: 'Olá {{nome_paciente}}, marcação de {{servico}} às {{hora_consulta}}.',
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
  const timeZone = vi.fn(() => 'Europe/Lisbon');
  TestBed.configureTestingModule({
    imports: [Communications],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: LOCALE_ID, useValue: 'pt-PT' },
      {
        provide: Session,
        useValue: {
          hasModule: () => true,
          isAdmin: () => admin,
          timeZone,
          contextEpoch: signal(0),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(Communications);
  fixture.detectChanges();
  return { fixture, http: TestBed.inject(HttpTestingController), timeZone };
}

function screen(fixture: ComponentFixture<Communications>) {
  const page = fixture.nativeElement as HTMLElement;
  const button = (label: string) => {
    fixture.detectChanges();
    const result = Array.from(page.querySelectorAll('button')).find((b) =>
      b.textContent?.includes(label),
    );
    if (!result) throw new Error(`Botão ausente: ${label}`);
    return result;
  };
  const automatic = () => {
    button('Envios automáticos').click();
    fixture.detectChanges();
  };
  const field = (name: string) => {
    fixture.detectChanges();
    const result =
      page.querySelector<HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement>(
        `[formControlName="${name}"]`,
      ) ??
      (name === 'reminderTemplateId'
        ? Array.from(page.querySelectorAll('label'))
            .find((label) => label.textContent?.includes('Lembrete antes da marcação'))
            ?.querySelector('select')
        : null);
    if (!result) throw new Error(`Campo ausente: ${name}`);
    return result;
  };
  const fill = (values: Record<string, string | number | boolean>, settings = false) => {
    if (settings) automatic();
    for (const [name, value] of Object.entries(values)) {
      const input = field(name);
      if (input instanceof HTMLInputElement && input.type === 'checkbox') {
        input.checked = Boolean(value);
        input.dispatchEvent(new Event('change', { bubbles: true }));
      } else {
        input.value = String(value);
        input.dispatchEvent(
          new Event(input instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }),
        );
      }
      fixture.detectChanges();
    }
  };
  const save = (settings = false) => {
    if (settings) automatic();
    fixture.detectChanges();
    const form = field(settings ? 'smsSender' : 'body').closest('form')!;
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    return new Promise<void>((resolve) => setTimeout(resolve));
  };
  return { page, button, automatic, field, fill, save };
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

function summaryBody(extra: Record<string, unknown> = {}) {
  return {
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
      nomePaciente: null,
      emailPaciente: null,
      telefonePaciente: null,
      servico: null,
      profissional: null,
      nomeGabinete: 'Sede Lisboa',
    },
    ...extra,
  };
}

async function load(
  http: HttpTestingController,
  templates: MessageTemplate[],
  nomePaciente: string | null,
  summary: Record<string, unknown> = {},
  savedSettings: Record<string, unknown> = settings,
) {
  http.expectOne('/api/communications/summary').flush({
    ...summaryBody(),
    previewContext: { ...summaryBody().previewContext, nomePaciente },
    ...summary,
  });
  http.expectOne('/api/communications/templates').flush(templates);
  http.expectOne('/api/communications/settings').flush(savedSettings);
  await new Promise((resolve) => setTimeout(resolve));
}

describe('Comunicações: só dados da base de dados', () => {
  it('mostra o aniversário ativo por defeito sem ativar os envios', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    screen(fixture).automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('SMS de aniversário');
    expect(page.textContent).toContain('12:00');
    expect(page.textContent).toContain('28/02');
    expect(
      (page.querySelector('[formControlName="birthdaySmsEnabled"]') as HTMLInputElement).checked,
    ).toBe(true);
    expect((screen(fixture).field('smsEnabled') as HTMLInputElement).checked).toBe(false);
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
          missing: ['Credenciais Resend (Resend__ApiKey, Resend__FromEmail)'],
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
    expect(page.textContent).not.toContain('Resend');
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
    const ui = screen(fixture);
    ui.fill({ body: 'Texto novo' });
    const saving = ui.save();
    const request = http.expectOne('/api/communications/templates/t1');
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toMatchObject({ body: 'Texto novo', version: 2, subject: null });
    request.flush({ ...template, body: 'Texto novo', version: 3 });
    await saving;
    ui.fill({ body: 'Texto seguinte' });
    const nextSave = ui.save();
    const next = http.expectOne('/api/communications/templates/t1');
    expect(next.request.body.version).toBe(3);
    next.flush({ ...template, body: 'Texto seguinte', version: 4 });
    await nextSave;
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
    const ui = screen(fixture);
    ui.fill(
      {
        smsEnabled: true,
        smsSender: 'ClinicaSol',
        reminderTemplateId: 't1',
        reminderHoursBefore: 12,
      },
      true,
    );
    expect(
      Array.from((ui.field('reminderTemplateId') as HTMLSelectElement).options).map(
        (option) => option.value,
      ),
    ).toEqual(['', 't1']);
    const saving = ui.save(true);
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
    const nextSave = ui.save(true);
    const next = http.expectOne('/api/communications/settings');
    expect(next.request.body.version).toBe(2);
    next.flush({ ...settings, version: 3 });
    await nextSave;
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
    await fixture.whenStable();
    http.expectOne('/api/communications/health').flush({ recentFailures: [] });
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
    expect(screen(fixture).field('name').value).toBe('Confirmação');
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
    expect(screen(fixture).field('name').value).toBe('Confirmação');
    http.verify();
  });
});

describe('Comunicações: proteção contra submissão dupla e recuperação de 412', () => {
  it('não duplica pedidos ao submeter os formulários enquanto aguarda resposta', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    const ui = screen(fixture);

    ui.fill({ name: 'Novo', channel: 'sms', body: 'Olá' });
    const firstSave = ui.save();
    const secondSave = ui.save();
    const post = http.expectOne('/api/communications/templates');
    post.flush({ ...template, id: 't-new', name: 'Novo', body: 'Olá', version: 1 });
    await Promise.all([firstSave, secondSave]);
    expect(http.match({ method: 'POST', url: '/api/communications/templates' })).toHaveLength(0);

    ui.fill({ smsEnabled: true, smsSender: 'ClinicaSol' }, true);
    const firstSettings = ui.save(true);
    const secondSettings = ui.save(true);
    const put = http.expectOne('/api/communications/settings');
    put.flush({ ...settings, saved: true, smsEnabled: true, smsSender: 'ClinicaSol', version: 1 });
    await Promise.all([firstSettings, secondSettings]);
    expect(http.match({ method: 'PUT', url: '/api/communications/settings' })).toHaveLength(0);
    http.verify();
  });

  it('reutiliza a chave de criação após falha e gera outra para um novo modelo', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    const ui = screen(fixture);
    const url = '/api/communications/templates';
    ui.fill({ name: 'Novo', body: 'Olá' });

    const first = ui.save();
    const original = http.expectOne(url);
    const key = original.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    original.error(new ProgressEvent('network error'));
    await first;

    const retry = ui.save();
    const repeated = http.expectOne(url);
    expect(repeated.request.headers.get('Idempotency-Key')).toBe(key);
    repeated.flush({ ...template, id: 'novo', name: 'Novo', body: 'Olá' });
    await retry;

    ui.button('Novo modelo').click();
    fixture.detectChanges();
    ui.fill({ name: 'Outro', body: 'Olá' });
    const next = ui.save();
    const nextRequest = http.expectOne(url);
    expect(nextRequest.request.headers.get('Idempotency-Key')).not.toBe(key);
    nextRequest.flush({ ...template, id: 'outro', name: 'Outro' });
    await next;
    http.verify();
  });

  it('bloqueia a edição, a troca e a gravação de modelos durante o GET após 412', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ body: 'Alterado localmente' });
    const savePromise = ui.save();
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
    const templatesGet = http.expectOne('/api/communications/templates');
    fixture.detectChanges();
    const text = page.querySelector<HTMLTextAreaElement>('textarea[formControlName="body"]')!;
    expect.soft(text.disabled).toBe(true);
    expect.soft(reloadBtn.textContent).toContain('A atualizar…');
    expect(
      Array.from(page.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Guardar modelo'),
      )?.disabled,
    ).toBe(true);
    ui.button('Novo modelo').click();
    fixture.detectChanges();
    expect(ui.field('name').value).toBe(template.name);
    await ui.save();
    http.expectNone({ method: 'PUT', url: '/api/communications/templates/t1' });
    templatesGet.flush([{ ...template, body: 'Versão recente', version: 5 }]);
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(ui.field('body').value).toBe('Versão recente');
    ui.fill({ body: 'Nova alteração' });
    const nextSave = ui.save();
    const next = http.expectOne('/api/communications/templates/t1');
    expect(next.request.body.version).toBe(5);
    next.flush({ ...template, body: 'Nova alteração', version: 6 });
    await nextSave;

    http.verify();
  });

  it('bloqueia a edição e a gravação das definições durante o GET após 412', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;
    ui.automatic();
    fixture.detectChanges();
    const settingsPromise = ui.save(true);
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
    const settingsGet = http.expectOne('/api/communications/settings');
    fixture.detectChanges();
    expect.soft(reloadSettingsBtn.textContent).toContain('A atualizar…');
    expect
      .soft(page.querySelector<HTMLInputElement>('[formControlName="smsSender"]')!.disabled)
      .toBe(true);
    expect(
      Array.from(page.querySelectorAll('button')).find((b) =>
        b.textContent?.includes('Guardar definições'),
      )?.disabled,
    ).toBe(true);
    await ui.save(true);
    http.expectNone({ method: 'PUT', url: '/api/communications/settings' });
    settingsGet.flush({ ...settings, version: 4 });
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    const nextSave = ui.save(true);
    const next = http.expectOne('/api/communications/settings');
    expect(next.request.body.version).toBe(4);
    next.flush({ ...settings, version: 5 });
    await nextSave;
    http.verify();
  });
});

describe('Comunicações: estados completos e confirmações', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;

  it('reserva geometria com esqueletos durante a primeira carga', async () => {
    const { fixture, http } = setup();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    expect(page.textContent).toContain('A carregar o estado dos envios');
    await load(http, [], null);
    fixture.detectChanges();
    http.verify();
  });

  it('uma nova tentativa de leitura mantém o painel de erro e o botão até à resposta', async () => {
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/settings').flush(settings);
    http
      .expectOne('/api/communications/templates')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await Promise.resolve();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Não foi possível carregar os modelos');

    button(page, 'Tentar novamente').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('Não foi possível carregar os modelos');
    const retrying = button(page, 'A tentar…') as HTMLButtonElement;
    expect(retrying.hasAttribute('disabled')).toBe(true);

    http.expectOne('/api/communications/templates').flush([template]);
    await Promise.resolve();
    fixture.detectChanges();
    expect(page.textContent).toContain('Lembrete');
    expect(page.textContent).not.toContain('Não foi possível carregar os modelos');
    http.verify();
  });

  it('formata a taxa de comparência em pt-PT', async () => {
    const { fixture, http } = setup();
    await load(http, [], null, { attendanceRate: 89.65 });
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('89,7 %');
    http.verify();
  });

  it('mostra os motivos e contagens acima da tabela e usa o fuso do gabinete', async () => {
    const { fixture, http, timeZone } = setup();
    timeZone.mockImplementation(() => 'Pacific/Kiritimati');
    await load(http, [template], null);
    const page = fixture.nativeElement as HTMLElement;
    button(page, 'Histórico de envios').click();
    fixture.detectChanges();
    http.expectOne('/api/communications/logs').flush([
      {
        id: 'l1',
        sentAt: '2026-11-25T10:00:00Z',
        recipientName: 'Maria Silva',
        recipientContact: '912345678',
        channel: 'sms',
        type: 'appointment.reminder',
        status: 'Delivered',
      },
    ]);
    await fixture.whenStable();
    http.expectOne('/api/communications/health').flush({
      recentFailures: [
        { reason: 'Saldo insuficiente', count: 3 },
        { reason: 'Contacto inválido', count: 1 },
      ],
    });
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const failures = root.querySelector('section[aria-labelledby="recent-failures-title"]')!;
    expect(failures.textContent).toContain('Saldo insuficiente · 3');
    expect(failures.textContent).toContain('Contacto inválido · 1');
    expect(failures.compareDocumentPosition(root.querySelector('table')!)).toBe(
      Node.DOCUMENT_POSITION_FOLLOWING,
    );

    await Promise.resolve();
    fixture.detectChanges();
    // 10:00 UTC já é 00:00 do dia seguinte em Kiritimati (UTC+14).
    expect(page.textContent).toContain('00:00');
    expect(page.textContent).toContain('26/11/2026');
    http.verify();
  });

  it('explica os campos inválidos ao tentar guardar pelo botão real', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ name: '' });
    ui.fill({ body: '' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('Indique o nome do modelo');
    expect(page.textContent).toContain('Escreva o texto da mensagem');
    expect(
      (page.querySelector('[formControlName="name"]') as HTMLInputElement).getAttribute(
        'aria-invalid',
      ),
    ).toBe('true');
    http.expectNone('/api/communications/templates/t1');

    ui.automatic();
    fixture.detectChanges();
    ui.fill(
      {
        smsEnabled: true,
        smsSender: '',
        quietHoursStart: '22:00',
        reminderHoursBefore: 12.5,
      },
      true,
    );
    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('Indique o remetente SMS.');
    expect(page.textContent).toContain('Indique o início e o fim do período de silêncio.');
    expect(page.textContent).toContain('Indique um valor inteiro entre 1 e 72 horas');
    expect(
      (page.querySelector('[formControlName="quietHoursStart"]') as HTMLInputElement).getAttribute(
        'aria-invalid',
      ),
    ).toBe('true');
    http.expectNone('/api/communications/settings');

    // Same bound on both ends is also rejected by the API (QuietHours requires start != end).
    ui.fill({ quietHoursEnd: '22:00' }, true);
    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    fixture.detectChanges();
    expect(page.textContent).toContain('O início e o fim não podem ser iguais.');
    http.expectNone('/api/communications/settings');
    http.verify();
  });

  it('explica os campos vazios de um modelo novo ao tentar guardar', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Novo modelo').click();
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('Indique o nome do modelo');
    expect(page.textContent).toContain('Escreva o texto da mensagem');
    http.expectNone('/api/communications/templates');
    http.verify();
  });

  it('oferece nova tentativa depois de uma falha de gravação sem perder o formulário', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ body: 'Texto novo' });
    const first = ui.save();
    http
      .expectOne('/api/communications/templates/t1')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await first;
    fixture.detectChanges();

    expect(page.textContent).toContain('Tentar novamente');
    expect((page.querySelector('[formControlName="body"]') as HTMLTextAreaElement).value).toBe(
      'Texto novo',
    );

    button(page, 'Tentar novamente').click();
    const retry = http.expectOne('/api/communications/templates/t1');
    expect(retry.request.body.body).toBe('Texto novo');
    retry.flush({ ...template, body: 'Texto novo', version: 3 });
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    expect(page.textContent).toContain('Modelo guardado');
    http.verify();
  });

  it('confirma antes de desligar envios automáticos obrigatórios', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      birthdaySmsEnabled: true,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;

    ui.automatic();
    fixture.detectChanges();
    ui.fill({ smsEnabled: false, birthdaySmsEnabled: false }, true);
    void ui.save(true);
    fixture.detectChanges();

    const dialog = page.querySelector('dialog')!;
    expect(dialog.textContent).toContain('SMS de aniversário');
    expect(dialog.textContent).toContain('deixam de ser enviados');
    expect(page.textContent).toContain('envios automáticos que o produto trata como obrigatórios');
    http.expectNone('/api/communications/settings');

    button(dialog as HTMLElement, 'Cancelar').click();
    fixture.detectChanges();
    expect(page.querySelector('dialog')).toBeNull();
    http.expectNone('/api/communications/settings');

    void ui.save(true);
    fixture.detectChanges();
    button(page.querySelector('dialog') as HTMLElement, 'Guardar mesmo assim').click();
    const request = http.expectOne('/api/communications/settings');
    expect(request.request.body.smsEnabled).toBe(false);
    request.flush({ ...saved, smsEnabled: false, version: 1 });
    await new Promise((resolve) => setTimeout(resolve));
    http.verify();
  });

  it('confirma antes de deixar um evento sem modelo', async () => {
    const saved = { ...settings, saved: true, reminderTemplateId: 't1' };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    const ui = screen(fixture);

    ui.automatic();
    fixture.detectChanges();
    ui.fill({ reminderTemplateId: '' }, true);
    void ui.save(true);
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('«Lembrete antes da marcação» fica sem modelo');
    http.expectNone('/api/communications/settings');
    http.verify();
  });

  it('confirma a troca de SMS para Email ao escolher outro modelo para o lembrete', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      emailEnabled: true,
      smsSender: 'ClinicaSol',
      reminderTemplateId: 't1',
    };
    const email = { ...template, id: 'email', channel: 'email' as const };
    const { fixture, http } = setup();
    await load(http, [template, email], null, {}, saved);
    screen(fixture).automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const select = Array.from(page.querySelectorAll('select')).find((field) =>
      field.closest('label')?.textContent?.includes('Lembrete antes da marcação'),
    )!;
    select.value = email.id;
    select.dispatchEvent(new Event('change'));
    button(page, 'Guardar definições').click();
    fixture.detectChanges();
    http.expectNone({ method: 'PUT', url: '/api/communications/settings' });
    const dialog = page.querySelector('dialog')!;
    expect(dialog.textContent).toContain('passa de SMS para Email');
    button(dialog, 'Guardar mesmo assim').click();
    const put = http.expectOne({ method: 'PUT', url: '/api/communications/settings' });
    expect(put.request.body.reminderTemplateId).toBe(email.id);
    put.flush({ ...saved, reminderTemplateId: email.id, version: 2 });
    http.verify();
  });

  it('confirma antes de desativar um modelo usado num envio automático', async () => {
    const saved = { ...settings, saved: true, reminderTemplateId: 't1' };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ active: false });
    void ui.save();
    fixture.detectChanges();

    expect(page.textContent).toContain('Este modelo é usado em «Lembrete antes da marcação»');
    http.expectNone('/api/communications/templates/t1');

    button(page.querySelector('dialog') as HTMLElement, 'Guardar mesmo assim').click();
    const request = http.expectOne('/api/communications/templates/t1');
    expect(request.request.body.active).toBe(false);
    request.flush({ ...template, active: false, version: 3 });
    await new Promise((resolve) => setTimeout(resolve));
    http.verify();
  });

  it('«Cancelar» repõe os valores carregados nos dois formulários', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();

    // «Inserir variável» is user work even though setValue() leaves the control pristine.
    button(page, 'Nome do cliente').click();
    fixture.detectChanges();
    expect(ui.button('Cancelar').disabled).toBe(false);
    expect(button(page, 'Cancelar').hasAttribute('disabled')).toBe(false);

    button(page, 'Cancelar').click();
    fixture.detectChanges();
    expect(ui.field('body').value).toBe(template.body);
    expect(ui.button('Cancelar').disabled).toBe(true);

    ui.automatic();
    fixture.detectChanges();
    ui.fill({ smsSender: 'ClinicaSol' }, true);

    fixture.detectChanges();
    button(page, 'Cancelar').click();
    fixture.detectChanges();
    expect(ui.field('smsSender').value).toBe('');
    http.verify();
  });

  it('«Inserir variável» num modelo intacto pede confirmação ao trocar de modelo', async () => {
    const { fixture, http } = setup();
    await load(http, [template, { ...template, id: 't2', name: 'Confirmação' }], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Nome do cliente').click();
    fixture.detectChanges();
    button(page, 'Confirmação').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('alterações por guardar');
    expect(screen(fixture).field('name').value).toBe(template.name);

    button(page, 'Descartar e trocar').click();
    fixture.detectChanges();
    expect(screen(fixture).field('name').value).toBe('Confirmação');
    http.verify();
  });

  it('insere o link de confirmação no lembrete e mantém a variável na pré-visualização', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const ui = screen(fixture);
    const area = ui.field('body') as HTMLTextAreaElement;
    ui.fill({ body: 'Confirme aqui ' });
    area.setSelectionRange(area.value.length, area.value.length);
    ui.button('Link de confirmação').click();
    fixture.detectChanges();

    expect(area.value).toBe('Confirme aqui {{link_confirmacao}}');
    expect(fixture.nativeElement.querySelector('p.whitespace-pre-wrap').textContent).toContain(
      area.value,
    );
    http.verify();
  });

  it('«Inserir variável» escreve na posição do cursor', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;
    const area = page.querySelector('[formControlName="body"]') as HTMLTextAreaElement;

    ui.fill({ body: 'Olá mundo' });
    fixture.detectChanges();
    area.setSelectionRange(4, 4);
    ui.button('Nome do cliente').click();
    fixture.detectChanges();

    expect(ui.field('body').value).toBe('Olá {{nome_paciente}}mundo');
    expect(area.selectionStart).toBe(4 + '{{nome_paciente}}'.length);
    http.verify();
  });
});

describe('Comunicações: entrega de modelos ativos', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;
  const tick = () => new Promise((resolve) => setTimeout(resolve));

  it('espera pelas definições antes de desativar um modelo usado num envio automático', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/templates').flush([template]);
    const pendingSettings = http.expectOne('/api/communications/settings');
    await tick();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    (page.querySelector('[formControlName="active"]') as HTMLInputElement).click();
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    await tick();
    fixture.detectChanges();

    // Definitions still in flight: no PUT and no warning yet.
    http.expectNone('/api/communications/templates/t1');
    expect(page.querySelector('dialog')).toBeNull();

    pendingSettings.flush(saved);
    await tick();
    fixture.detectChanges();

    expect(page.textContent).toContain('Este modelo é usado em «Lembrete antes da marcação»');
    button(page.querySelector('dialog') as HTMLElement, 'Guardar mesmo assim').click();
    const request = http.expectOne('/api/communications/templates/t1');
    expect(request.request.body.active).toBe(false);
    request.flush({ ...template, active: false, version: 3 });
    await tick();
    http.verify();
  });

  it('explica a falha das definições e permite recuperar antes de desativar', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/templates').flush([template]);
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    (page.querySelector('[formControlName="active"]') as HTMLInputElement).click();
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    await tick();
    fixture.detectChanges();

    // The save retried the failed read once; still down, so nothing is sent.
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();

    expect(page.textContent).toContain('Não foi possível confirmar os envios automáticos');
    http.expectNone('/api/communications/templates/t1');

    button(page, 'Tentar novamente').click();
    http.expectOne('/api/communications/settings').flush(saved);
    await tick();
    fixture.detectChanges();

    expect(page.textContent).toContain('Este modelo é usado em «Lembrete antes da marcação»');
    http.verify();
  });

  it('avisa quando a mudança de canal altera o envio de um evento automático', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      emailEnabled: true,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const channel = page.querySelector('[formControlName="channel"]') as HTMLSelectElement;
    channel.value = 'email';
    channel.dispatchEvent(new Event('change'));
    screen(fixture).fill({ subject: 'Lembrete' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    const dialog = page.querySelector('dialog')!;
    expect(dialog.textContent).toContain('passa de SMS para Email');
    http.expectNone('/api/communications/templates/t1');

    button(dialog as HTMLElement, 'Guardar mesmo assim').click();
    const request = http.expectOne('/api/communications/templates/t1');
    expect(request.request.body.channel).toBe('email');
    request.flush({ ...template, channel: 'email', version: 3 });
    await tick();
    http.verify();
  });

  it('explica que o envio deixa de sair quando o novo canal está desligado', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      emailEnabled: false,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const channel = page.querySelector('[formControlName="channel"]') as HTMLSelectElement;
    channel.value = 'email';
    channel.dispatchEvent(new Event('change'));
    screen(fixture).fill({ subject: 'Lembrete' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    const dialog = page.querySelector('dialog')!;
    expect(dialog.textContent).toContain('deixa de sair');
    http.expectNone('/api/communications/templates/t1');
    http.verify();
  });

  it('inclui o aniversário ao avisar que desligar só o SMS corta os envios', async () => {
    const saved = { ...settings, saved: true, smsEnabled: true, birthdaySmsEnabled: true };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    const ui = screen(fixture);
    ui.automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ smsEnabled: false }, true);
    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    fixture.detectChanges();

    const dialog = page.querySelector('dialog')!;
    expect(dialog.textContent).toContain('SMS de aniversário');
    expect(dialog.textContent).toContain('canal SMS fica desligado');
    http.expectNone('/api/communications/settings');
    http.verify();
  });
});

describe('Comunicações: gravação sem perda de trabalho', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;
  const tick = () => new Promise((resolve) => setTimeout(resolve));

  it('bloqueia edições e troca de modelo enquanto um modelo está a ser guardado', async () => {
    const { fixture, http } = setup();
    await load(http, [template, { ...template, id: 't2', name: 'Confirmação' }], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const body = () => page.querySelector('[formControlName="body"]') as HTMLTextAreaElement;

    body().value = 'Texto novo';
    body().dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    const request = http.expectOne('/api/communications/templates/t1');
    expect(body().disabled).toBe(true);
    button(page, 'Confirmação').click();
    fixture.detectChanges();
    expect(screen(fixture).field('name').value).toBe(template.name);
    expect(page.querySelector('dialog')).toBeNull();

    request.flush({ ...template, body: 'Texto novo', version: 3 });
    await tick();
    fixture.detectChanges();
    expect(body().disabled).toBe(false);
    expect(body().value).toBe('Texto novo');
    http.verify();
  });

  it('bloqueia as definições enquanto são guardadas', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    ui.automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ smsSender: 'ClinicaSol' }, true);
    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    fixture.detectChanges();

    const request = http.expectOne('/api/communications/settings');
    const sender = page.querySelector('[formControlName="smsSender"]') as HTMLInputElement;
    expect(sender.disabled).toBe(true);

    request.flush({ ...settings, saved: true, smsSender: 'ClinicaSol', version: 1 });
    await tick();
    fixture.detectChanges();
    expect(sender.disabled).toBe(false);
    http.verify();
  });

  it('uma falha de permissão na gravação mantém o rascunho e explica o motivo', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ body: 'Texto novo' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();

    http
      .expectOne('/api/communications/templates/t1')
      .flush({ title: 'Sem permissão' }, { status: 403, statusText: 'Forbidden' });
    await tick();
    fixture.detectChanges();

    expect(page.textContent).toContain('Não tem permissão para esta ação');
    expect((page.querySelector('[formControlName="body"]') as HTMLTextAreaElement).value).toBe(
      'Texto novo',
    );
    expect(
      Array.from(page.querySelectorAll('button')).some((b) =>
        b.textContent?.includes('Tentar novamente'),
      ),
    ).toBe(true);
    http.verify();
  });
});

describe('Comunicações: navegação e recuperação', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;

  it('o separador ativo distingue-se sem competir com a ação principal', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const active = Array.from(page.querySelectorAll('nav button')).find((b) =>
      b.textContent?.includes('Modelos de mensagem'),
    )!;
    expect(active.className).toContain('underline');
    expect(active.className).not.toContain('bg-brand-700');
    expect(button(page, 'Guardar modelo').className).toContain('bg-brand-700');
    http.verify();
  });

  it('devolve o foco ao painel depois de uma leitura recuperada', async () => {
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/settings').flush(settings);
    http
      .expectOne('/api/communications/templates')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Tentar novamente').click();
    http.expectOne('/api/communications/templates').flush([template]);
    await fixture.whenStable();
    fixture.detectChanges();

    const heading = Array.from(page.querySelectorAll('h2')).find((h) =>
      h.textContent?.includes('Modelos'),
    )!;
    expect(document.activeElement).toBe(heading);
    http.verify();
  });

  it('devolve o foco às definições quando o retry de modelos corre na aba automática', async () => {
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/settings').flush(settings);
    http
      .expectOne('/api/communications/templates')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    const ui = screen(fixture);
    ui.automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    button(page, 'Tentar novamente').click();
    http.expectOne('/api/communications/templates').flush([template]);
    await fixture.whenStable();
    fixture.detectChanges();

    const heading = Array.from(page.querySelectorAll('h2')).find((h) =>
      h.textContent?.includes('Envios automáticos'),
    )!;
    expect(document.activeElement).toBe(heading);
    http.verify();
  });
});

describe('Comunções: espera das definições sem estados intermédios', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;
  const tick = () => new Promise((resolve) => setTimeout(resolve));

  it('bloqueia o formulário e mostra progresso enquanto as definições carregam', async () => {
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http
      .expectOne('/api/communications/templates')
      .flush([template, { ...template, id: 't2', name: 'Confirmação' }]);
    const pendingSettings = http.expectOne('/api/communications/settings');
    await tick();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    (page.querySelector('[formControlName="active"]') as HTMLInputElement).click();
    fixture.detectChanges();
    const save = button(page, 'Guardar modelo') as HTMLButtonElement;
    save.click();
    save.click();
    fixture.detectChanges();

    expect(save.textContent).toContain('A guardar…');
    expect(save.disabled).toBe(true);
    button(page, 'Confirmação').click();
    fixture.detectChanges();
    expect(screen(fixture).field('name').value).toBe(template.name);
    expect(page.querySelector('dialog')).toBeNull();
    http.expectNone('/api/communications/templates/t1');

    pendingSettings.flush(settings);
    await tick();
    fixture.detectChanges();
    const requests = http.match('/api/communications/templates/t1');
    expect(requests.length).toBe(1);
    requests[0].flush({ ...template, active: false, version: 3 });
    await tick();
    http.verify();
  });

  it('limpa o erro de confirmação quando as definições recuperam', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: true,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/templates').flush([template]);
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    (page.querySelector('[formControlName="active"]') as HTMLInputElement).click();
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    await tick();
    fixture.detectChanges();
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();

    expect(page.textContent).toContain('Não foi possível confirmar os envios automáticos');

    button(page, 'Tentar novamente').click();
    await tick();
    fixture.detectChanges();
    http.expectOne('/api/communications/settings').flush(saved);
    await tick();
    fixture.detectChanges();

    expect(page.textContent).not.toContain('Não foi possível confirmar os envios automáticos');
    expect(page.textContent).toContain('Este modelo é usado em «Lembrete antes da marcação»');
    http.verify();
  });
});

describe('Comunicações: foco no primeiro campo inválido', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;

  it('foca o nome ao tentar guardar um modelo sem nome válido', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const ui = screen(fixture);

    ui.fill({ name: '   ' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Indique o nome do modelo');
    const name = page.querySelector('[formControlName="name"]') as HTMLElement;
    expect(document.activeElement).toBe(name);
    http.expectNone('/api/communications/templates/t1');
    http.verify();
  });

  it('foca o remetente SMS ao tentar guardar definições incompletas', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    ui.automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    ui.fill({ smsEnabled: true, smsSender: '' }, true);
    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Indique o remetente SMS.');
    const sender = page.querySelector('[formControlName="smsSender"]') as HTMLElement;
    expect(document.activeElement).toBe(sender);
    http.expectNone('/api/communications/settings');
    http.verify();
  });
});

describe('Comunicações: contrato de campos de texto', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;

  it('exige assunto em modelos de email antes de chamar a API', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const ui = screen(fixture);

    button(page, 'Novo modelo').click();
    fixture.detectChanges();
    const channel = page.querySelector('[formControlName="channel"]') as HTMLSelectElement;
    channel.value = 'email';
    channel.dispatchEvent(new Event('change'));
    ui.fill({ name: 'Promoções', body: 'Olá {{nome_paciente}}' });
    fixture.detectChanges();

    button(page, 'Guardar modelo').click();
    fixture.detectChanges();
    expect(page.textContent).toContain('Indique o assunto do email.');
    http.expectNone('/api/communications/templates');

    ui.fill({ subject: '   ' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();
    expect(page.textContent).toContain('Indique o assunto do email.');
    http.expectNone('/api/communications/templates');

    ui.fill({ subject: 'Novidades do gabinete' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    const request = http.expectOne('/api/communications/templates');
    expect(request.request.method).toBe('POST');
    request.flush({ ...template, id: 't-email', name: 'Promoções', channel: 'email' });
    await new Promise((resolve) => setTimeout(resolve));
    http.verify();
  });

  it('rejeita nome e texto só com espaços antes de chamar a API', async () => {
    const { fixture, http } = setup();
    await load(http, [], null);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const ui = screen(fixture);

    button(page, 'Novo modelo').click();
    fixture.detectChanges();
    ui.fill({ name: '   ', body: '  ' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('Indique o nome do modelo');
    expect(page.textContent).toContain('Escreva o texto da mensagem');
    http.expectNone('/api/communications/templates');
    http.verify();
  });
});

describe('Comunicações: overflow e avisos de canal', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;
  const tick = () => new Promise((resolve) => setTimeout(resolve));

  it('a pré-visualização e os campos de eventos estão protegidos contra overflow', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const preview = page.querySelector('p.whitespace-pre-wrap') as HTMLElement;
    expect(preview.className).toContain('wrap-anywhere');

    ui.automatic();
    fixture.detectChanges();
    const labels = Array.from(page.querySelectorAll('label'));
    for (const text of ['Confirmação ao marcar', 'Lembrete (horas antes)']) {
      const label = labels.find((item) => item.textContent?.includes(text))!;
      expect(label.className).toContain('min-w-0');
    }
    http.verify();
  });

  it('não pede confirmação quando o novo canal passa a estar ligado', async () => {
    const saved = {
      ...settings,
      saved: true,
      smsEnabled: false,
      emailEnabled: true,
      reminderTemplateId: 't1',
    };
    const { fixture, http } = setup();
    await load(http, [template], null, {}, saved);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const ui = screen(fixture);

    const channel = page.querySelector('[formControlName="channel"]') as HTMLSelectElement;
    channel.value = 'email';
    channel.dispatchEvent(new Event('change'));
    ui.fill({ subject: 'Lembrete' });
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    fixture.detectChanges();

    expect(page.querySelector('dialog')).toBeNull();
    const requests = http.match('/api/communications/templates/t1');
    expect(requests.length).toBe(1);
    expect(requests[0].request.body.channel).toBe('email');
    requests[0].flush({ ...template, channel: 'email', subject: 'Lembrete', version: 3 });
    await tick();
    http.verify();
  });
});

describe('Comunicações: erros de gravação e retries', () => {
  const button = (page: HTMLElement, label: string) =>
    Array.from(page.querySelectorAll('button')).find((item) => item.textContent?.includes(label))!;
  const tick = () => new Promise((resolve) => setTimeout(resolve));

  it('«Cancelar» limpa o erro de gravação do modelo e das definições', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const body = page.querySelector('[formControlName="body"]') as HTMLTextAreaElement;
    body.value = 'Texto novo';
    body.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button(page, 'Guardar modelo').click();
    http
      .expectOne('/api/communications/templates/t1')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();
    expect(page.textContent).toContain('temporariamente indisponível');

    button(page, 'Cancelar').click();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('temporariamente indisponível');

    ui.automatic();
    fixture.detectChanges();
    ui.fill({ smsSender: 'ClinicaSol' }, true);

    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();
    const form = page.querySelector('form[aria-labelledby="automatic-title"]') as HTMLElement;
    expect(form.textContent).toContain('temporariamente indisponível');

    button(form, 'Cancelar').click();
    fixture.detectChanges();
    expect(form.textContent).not.toContain('temporariamente indisponível');
    http.verify();
  });

  it('o retry de leitura mostra «A tentar…» enquanto o pedido está pendente', async () => {
    const { fixture, http } = setup();
    http.expectOne('/api/communications/summary').flush(summaryBody());
    http.expectOne('/api/communications/settings').flush(settings);
    http
      .expectOne('/api/communications/templates')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    const retry = button(page, 'Tentar novamente') as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();

    expect(retry.textContent).toContain('A tentar…');
    expect(retry.disabled).toBe(true);

    http.expectOne('/api/communications/templates').flush([template]);
    await tick();
    fixture.detectChanges();
    http.verify();
  });

  it('oferece nova tentativa depois de uma falha de gravação nas definições', async () => {
    const { fixture, http } = setup();
    await load(http, [template], null);
    const ui = screen(fixture);
    ui.automatic();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const form = page.querySelector('form[aria-labelledby="automatic-title"]') as HTMLElement;

    ui.fill({ smsEnabled: true, smsSender: 'ClinicaSol' }, true);
    fixture.detectChanges();
    button(page, 'Guardar definições').click();
    http
      .expectOne('/api/communications/settings')
      .flush({}, { status: 503, statusText: 'Service Unavailable' });
    await tick();
    fixture.detectChanges();
    expect(form.textContent).toContain('temporariamente indisponível');

    button(form, 'Tentar novamente').click();
    const retry = http.expectOne('/api/communications/settings');
    retry.flush({
      ...settings,
      saved: true,
      smsEnabled: true,
      smsSender: 'ClinicaSol',
      version: 1,
    });
    await tick();
    fixture.detectChanges();
    expect(form.textContent).toContain('Definições guardadas');
    http.verify();
  });
});
