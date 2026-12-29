import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError, type Observable } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';
import { Patient, User } from '../../core/models';
import { PatientEditor } from './patient-editor';

const originalShowModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal');
beforeEach(() => {
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
    configurable: true,
    value(this: HTMLDialogElement) {
      this.open = true;
      this.close = () => {
        this.open = false;
      };
    },
  });
});
afterEach(() => {
  if (originalShowModal)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
  else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

const record: Patient = {
  id: 'patient',
  name: 'Cliente teste',
  phone: '+351912000701',
  email: null,
  taxNumber: null,
  active: true,
  version: 1,
};

async function setup(patient: Patient | null = null, current = of(patient!)) {
  const api = {
    patient: vi.fn<(id: string) => Observable<Patient>>().mockReturnValue(current),
    createPatient: vi.fn<(value: unknown) => Observable<Patient>>().mockReturnValue(of(record)),
    updatePatient: vi
      .fn<(patient: Patient, value: Record<string, unknown>) => Observable<Patient>>()
      .mockReturnValue(of(record)),
  };
  TestBed.configureTestingModule({
    imports: [PatientEditor],
    providers: [{ provide: ClinicApi, useValue: api }],
  });
  const fixture = TestBed.createComponent(PatientEditor);
  fixture.componentRef.setInput('patient', patient);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return { fixture, api, component: fixture.componentInstance };
}

function edit(host: HTMLElement, name: string, value: string): void {
  const input = host.querySelector<HTMLInputElement>(`[formcontrolname="${name}"]`)!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

function backdropClick(dialog: Element): void {
  for (const event of ['pointerdown', 'pointerup', 'click']) {
    dialog.dispatchEvent(new MouseEvent(event, { bubbles: true, clientX: -1 }));
  }
}

function buttonByText(root: ParentNode, label: string): HTMLButtonElement {
  return Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(
    (button) => button.textContent?.trim() === label,
  )!;
}

it('CX-105 recarrega a versão após 412, conserva os campos editados e reconcilia os restantes', async () => {
  const { component, fixture, api } = await setup({ ...record, birthDate: '2000-01-01' });
  const host = fixture.nativeElement as HTMLElement;
  edit(host, 'name', 'Nome do rascunho');
  edit(host, 'birthDate', '2001-02-02');
  api.updatePatient.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })));
  api.patient.mockReturnValueOnce(
    of({
      ...record,
      birthDate: '2002-03-03',
      email: 'cliente@example.test',
      version: 2,
    }),
  );
  await component.submit();
  fixture.detectChanges();
  expect(api.patient).toHaveBeenCalledTimes(2);
  expect(component['form'].controls.name.value).toBe('Nome do rascunho');
  expect(component['form'].controls.email.value).toBe('cliente@example.test');
  expect(host.textContent).toContain('valor atual na ficha: 2002-03-03');
  await component.submit();
  expect(api.updatePatient).toHaveBeenCalledOnce();
  buttonByText(host, 'Manter os meus valores').click();
  await component.submit();
  expect(api.updatePatient).toHaveBeenLastCalledWith(
    expect.objectContaining({ version: 2 }),
    expect.objectContaining({ name: 'Nome do rascunho', birthDate: '2001-02-02' }),
  );
});

it('avisa junto ao telefone inválido e permite criar o cliente', async () => {
  const { fixture, api } = await setup();
  const host = fixture.nativeElement as HTMLElement;
  edit(host, 'name', 'Cliente fictício');
  edit(host, 'phone', '123');
  fixture.detectChanges();
  const phone = host.querySelector<HTMLInputElement>('[formcontrolname="phone"]')!;
  expect(host.querySelector('#' + phone.getAttribute('aria-describedby'))?.textContent).toContain(
    'os lembretes SMS podem falhar',
  );
  expect(phone.getAttribute('aria-invalid')).toBeNull();
  host
    .querySelector('form')!
    .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  await fixture.whenStable();
  expect(api.createPatient).toHaveBeenCalledWith(expect.objectContaining({ phone: '+351123' }));
});

it('confirma o descarte das alterações de uma ficha com uma ação de perigo', async () => {
  const { fixture } = await setup(record);
  const host = fixture.nativeElement as HTMLElement;
  edit(host, 'name', 'Rascunho fictício');
  backdropClick(host.querySelector('dialog')!);
  fixture.detectChanges();
  expect(host.textContent).toContain('Descartar alterações?');
  expect(buttonByText(host, 'Descartar e fechar').getAttribute('variant')).toBe('danger');
});

describe('Data de nascimento na ficha', () => {
  it('permite criar um cliente sem XD com data opcional', async () => {
    const { component, api } = await setup();
    component['form'].patchValue({ name: 'Cliente teste', birthDate: '2000-02-29' });
    await component.submit();
    expect(api.createPatient).toHaveBeenCalledWith(
      expect.objectContaining({ birthDate: '2000-02-29' }),
    );
  });

  it('mostra a data XD só de leitura e não a envia numa alteração dos contactos', async () => {
    const { component, api, fixture } = await setup({
      ...record,
      birthDate: '1990-08-15',
      birthDateReadOnly: true,
    });
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Data fornecida pelo XD');
    expect(component['form'].controls.birthDate.disabled).toBe(true);
    await component.submit();
    expect(api.updatePatient).toHaveBeenCalled();
    expect(api.updatePatient.mock.calls[0][1]).not.toHaveProperty('birthDate');
  });

  it('permite retirar a data local enviando null explicitamente', async () => {
    const { component, api } = await setup({
      ...record,
      birthDate: '1990-08-15',
      birthDateReadOnly: false,
    });
    component['form'].controls.birthDate.setValue('');
    await component.submit();
    expect(api.updatePatient.mock.calls[0][1]).toHaveProperty('birthDate', null);
  });

  it('não bloqueia outros campos quando a data de nascimento do servidor ainda é hoje noutro fuso', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    // 2026-12-29T00:30Z já é 2026-12-29 em Lisboa mas ainda 2026-12-28 nos Açores (UTC-1).
    vi.setSystemTime(new Date('2026-12-29T00:30:00Z'));
    try {
      const azores: User = {
        id: 'user',
        name: 'Utilizador',
        roles: ['Reception'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: 'Atlantic/Azores',
        activeModules: ['Core'],
        capabilities: [],
      };
      const { fixture, api, component } = await setup({
        ...record,
        birthDate: '2026-12-29',
        birthDateReadOnly: false,
      });
      TestBed.inject(Session).user.set(azores);
      fixture.detectChanges();
      const host = fixture.nativeElement as HTMLElement;
      const control = component['form'].controls.birthDate;
      expect(control.hasError('futureDate')).toBe(false);

      edit(host, 'phone', '912000703');
      await component.submit();
      expect(api.updatePatient).toHaveBeenCalledOnce();
      const payload = api.updatePatient.mock.calls[0][1];
      expect(payload).toMatchObject({ phone: '+351912000703' });
      expect(payload).not.toHaveProperty('birthDate');

      control.setValue('');
      await component.submit();
      expect(api.updatePatient).toHaveBeenCalledTimes(2);
      expect(api.updatePatient.mock.calls[1][1]).toHaveProperty('birthDate', null);
    } finally {
      vi.restoreAllMocks();
      vi.useRealTimers();
    }
  });

  it('continua a validar a data de nascimento quando o valor muda de facto noutro fuso', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-29T00:30:00Z'));
    try {
      const azores: User = {
        id: 'user',
        name: 'Utilizador',
        roles: ['Reception'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: 'Atlantic/Azores',
        activeModules: ['Core'],
        capabilities: [],
      };
      const { api, component } = await setup({
        ...record,
        birthDate: '2026-12-28',
        birthDateReadOnly: false,
      });
      TestBed.inject(Session).user.set(azores);
      const control = component['form'].controls.birthDate;

      control.setValue('2000-01-01');
      expect(control.hasError('futureDate')).toBe(false);
      control.setValue('2026-12-29');
      expect(control.hasError('futureDate')).toBe(true);
      await component.submit();
      expect(api.updatePatient).not.toHaveBeenCalled();
    } finally {
      vi.restoreAllMocks();
      vi.useRealTimers();
    }
  });

  it('bloqueia a submissão enquanto a marcação inicial carrega e envia a versão atualizada do servidor', async () => {
    const pending = new Subject<Patient>();
    const { fixture, api, component } = await setup(record, pending);
    const host = fixture.nativeElement as HTMLElement;

    const submitBtn = buttonByText(host, 'A consultar a data…');
    expect(submitBtn.disabled).toBe(true);
    expect(submitBtn.getAttribute('aria-busy')).toBe('true');
    const phone = host.querySelector<HTMLInputElement>('[formcontrolname="phone"]')!;
    expect(phone.placeholder).toBe('912 345 678');
    edit(host, 'name', 'Nome que editei');
    await component.submit();
    expect(api.updatePatient).not.toHaveBeenCalled();

    pending.next({
      ...record,
      version: 5,
      phone: '+447700900123',
      email: 'outro@example.test',
      birthDate: '1988-04-12',
      birthDateReadOnly: false,
    });
    pending.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(submitBtn.disabled).toBe(false);
    expect(phone.placeholder).toBe('7123 456789');
    const dialCode = host.querySelector<HTMLSelectElement>('[formcontrolname="countryCode"]')!;
    expect(dialCode.selectedOptions[0]?.textContent?.trim()).toMatch(/^\+44/);
    await component.submit();
    expect(api.updatePatient).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'patient', version: 5 }),
      expect.objectContaining({
        name: 'Nome que editei',
        phone: '+447700900123',
        email: 'outro@example.test',
      }),
    );
    // A data veio do servidor e não foi alterada: não é reenviada no update.
    expect(api.updatePatient.mock.calls[0][1]).not.toHaveProperty('birthDate');
  });

  it.each([
    ['Usar os valores da ficha', '+447700900124'],
    ['Manter os meus valores', '+351912000702'],
  ])('pede decisão para o mesmo contacto editado dos dois lados: %s', async (choice, expected) => {
    const pending = new Subject<Patient>();
    const { fixture, api, component } = await setup(record, pending);
    const host = fixture.nativeElement as HTMLElement;
    edit(host, 'phone', '912000702');
    pending.next({ ...record, version: 2, phone: '+447700900124' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.textContent).toContain('+447700900124');
    expect(buttonByText(host, 'Guardar alterações').disabled).toBe(true);
    await component.submit();
    expect(api.updatePatient).not.toHaveBeenCalled();

    buttonByText(host, choice).click();
    fixture.detectChanges();
    await component.submit();
    expect(api.updatePatient).toHaveBeenCalledWith(
      expect.objectContaining({ version: 2 }),
      expect.objectContaining({ phone: expected }),
    );
  });

  it('recupera da falha de leitura da data e não envia a data incerta', async () => {
    const { fixture, api, component } = await setup(
      { ...record, birthDate: '1990-08-15' },
      throwError(() => new Error('offline')),
    );
    expect(fixture.nativeElement.textContent).toContain('Data por confirmar');
    expect(fixture.nativeElement.querySelector('button[type="submit"]').disabled).toBe(false);
    await component.submit();
    expect(api.updatePatient.mock.calls[0][1]).not.toHaveProperty('birthDate');
  });

  it('mostra progresso no botão tocado, impede repetição e permite tentar de novo após falha', async () => {
    const { fixture, api } = await setup();
    const host = fixture.nativeElement as HTMLElement;
    const pending = new Subject<Patient>();
    api.createPatient.mockReturnValueOnce(pending);
    edit(host, 'name', 'Cliente teste');

    const submit = buttonByText(host, 'Criar cliente');
    submit.click();
    submit.click();
    fixture.detectChanges();
    expect(submit.disabled).toBe(true);
    expect(submit.getAttribute('aria-busy')).toBe('true');
    expect(submit.classList.contains('disabled:opacity-100')).toBe(true);
    expect(submit.textContent).toContain('A guardar…');
    expect(api.createPatient).toHaveBeenCalledTimes(1);

    pending.error(new Error('offline'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(submit.disabled).toBe(false);
    expect(host.querySelector('[role="alert"]')).not.toBeNull();
    expect(host.querySelector<HTMLInputElement>('[formcontrolname="name"]')?.value).toBe(
      'Cliente teste',
    );
  });

  it('pede confirmação ao fechar por backdrop com dados por guardar', async () => {
    const { fixture, component } = await setup();
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;

    component['form'].controls.name.setValue('Nome por guardar');
    component['form'].controls.name.markAsDirty();
    fixture.detectChanges();
    backdropClick(dialog);
    fixture.detectChanges();

    expect(closed).not.toHaveBeenCalled();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Descartar cliente?');

    buttonByText(fixture.nativeElement as HTMLElement, 'Continuar a editar').click();
    fixture.detectChanges();
    expect(closed).not.toHaveBeenCalled();
    expect((fixture.nativeElement as HTMLElement).querySelectorAll('dialog')).toHaveLength(1);

    backdropClick(dialog);
    fixture.detectChanges();
    buttonByText(fixture.nativeElement as HTMLElement, 'Descartar e fechar').click();
    expect(closed).toHaveBeenCalledOnce();
  });

  it('fecha por backdrop quando o formulário está limpo', async () => {
    const { fixture } = await setup();
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    const dialog = (fixture.nativeElement as HTMLElement).querySelector('dialog')!;

    backdropClick(dialog);

    expect(closed).toHaveBeenCalledOnce();
  });

  it('bloqueia as ações de confirmação enquanto a ficha está ocupada', async () => {
    const { fixture, component } = await setup();
    const close = vi.fn();
    component.closed.subscribe(close);
    component['confirmDiscard'].set(true);
    component['busy'].set(true);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    expect(buttonByText(root, 'Continuar a editar').disabled).toBe(true);
    expect(buttonByText(root, 'Descartar e fechar').disabled).toBe(true);
    component['discardAndClose']();
    expect(close).not.toHaveBeenCalled();
  });
});

describe('Erros de validação no editor', () => {
  function control(fixture: { nativeElement: HTMLElement }, name: string) {
    return fixture.nativeElement.querySelector<HTMLElement>(`[formcontrolname="${name}"]`)!;
  }

  it('associa cada erro ao respetivo campo e foca o primeiro inválido', async () => {
    const { fixture, component, api } = await setup();
    component['form'].patchValue({ name: '', email: 'nao-e-email' });
    const name = control(fixture, 'name');
    const focus = name.focus.bind(name);
    const focusSpy = vi.spyOn(name, 'focus').mockImplementation(() => {
      expect(name.closest('dialog')?.open).toBe(true);
      expect(
        document.getElementById(name.getAttribute('aria-describedby') ?? '')?.textContent,
      ).toContain('nome');
      focus();
    });
    await component.submit();
    fixture.detectChanges();

    expect(api.createPatient).not.toHaveBeenCalled();
    const email = control(fixture, 'email');
    expect(name.getAttribute('aria-invalid')).toBe('true');
    expect(email.getAttribute('aria-invalid')).toBe('true');
    expect(control(fixture, 'taxNumber').getAttribute('aria-invalid')).toBeNull();

    const nameErrorId = name.getAttribute('aria-describedby');
    const emailErrorId = email.getAttribute('aria-describedby');
    expect(nameErrorId).toBeTruthy();
    expect(emailErrorId).toBeTruthy();
    expect(nameErrorId).not.toBe(emailErrorId);
    expect(fixture.nativeElement.querySelector(`#${nameErrorId}`)?.textContent).toContain('nome');
    expect(fixture.nativeElement.querySelector(`#${emailErrorId}`)?.textContent).toContain('email');
    for (const [field, label] of [
      [name, 'Nome'],
      [email, 'Email'],
    ] as const) {
      expect(
        fixture.nativeElement.querySelector(`label[for="${field.id}"]`)?.textContent.trim(),
      ).toBe(label);
    }
    expect(focusSpy).toHaveBeenCalledTimes(1);
    // Errors are linked to fields, not re-announced live regions.
    expect(fixture.nativeElement.querySelectorAll('.field-error[role="alert"]')).toHaveLength(0);
    // Focus lands on the first invalid field in DOM order (name before email).
    expect(document.activeElement).toBe(name);
  });

  it('rejeita data futura e associa a instrução e o erro ao campo', async () => {
    const { fixture, api, component } = await setup();
    edit(fixture.nativeElement, 'name', 'Cliente teste');
    edit(fixture.nativeElement, 'birthDate', '2999-11-25');
    await component.submit();
    fixture.detectChanges();
    const date = control(fixture, 'birthDate');
    expect(date.getAttribute('aria-invalid')).toBe('true');
    expect(
      date
        .getAttribute('aria-describedby')
        ?.split(' ')
        .map((id) => document.getElementById(id)?.textContent?.trim()),
    ).toEqual([
      expect.stringContaining('SMS de aniversário'),
      'Indique uma data de nascimento até hoje.',
    ]);
    expect(document.activeElement).toBe(date);
    expect(api.createPatient).not.toHaveBeenCalled();
  });

  it('compara a data de nascimento com o dia do gabinete e não com UTC', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    // 2026-12-29T00:30Z ainda é 2026-12-28 às 23:30 nos Açores (UTC-1).
    vi.setSystemTime(new Date('2026-12-29T00:30:00Z'));
    try {
      const azores: User = {
        id: 'user',
        name: 'Utilizador',
        roles: ['Reception'],
        clinicId: 'clinic',
        clinicName: 'Gabinete',
        timeZone: 'Atlantic/Azores',
        activeModules: ['Core'],
        capabilities: [],
      };
      const { component } = await setup();
      TestBed.inject(Session).user.set(azores);
      const control = component['form'].controls.birthDate;

      control.setValue('2026-12-28');
      expect(control.hasError('futureDate')).toBe(false);
      control.setValue('2026-12-29');
      expect(control.hasError('futureDate')).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });

  it('atravessa a meia-noite do gabinete e revalida a data sem a reintroduzir', async () => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    // 2026-07-14T22:30Z são 23:30 em Lisboa (UTC+1): falta meia hora para o dia do gabinete virar.
    vi.setSystemTime(new Date('2026-07-14T22:30:00Z'));
    try {
      const { component, fixture } = await setup();
      expect(component['today']()).toBe('2026-07-14');
      const control = component['form'].controls.birthDate;
      control.setValue('2026-07-15');
      fixture.detectChanges();
      expect(control.hasError('futureDate')).toBe(true);

      vi.advanceTimersByTime(31 * 60_000);
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();

      expect(component['today']()).toBe('2026-07-15');
      expect(control.value).toBe('2026-07-15');
      expect(control.hasError('futureDate')).toBe(false);
      expect(control.touched).toBe(false);
    } finally {
      vi.restoreAllMocks();
      vi.useRealTimers();
    }
  });

  it('gera ids únicos por instância para os erros', async () => {
    const api = {
      patient: vi.fn<(id: string) => Observable<Patient>>().mockReturnValue(of(record)),
      createPatient: vi.fn<(value: unknown) => Observable<Patient>>().mockReturnValue(of(record)),
      updatePatient: vi.fn().mockReturnValue(of(record)),
    };
    TestBed.configureTestingModule({
      imports: [PatientEditor],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
    const fixtures = [
      TestBed.createComponent(PatientEditor),
      TestBed.createComponent(PatientEditor),
    ];
    for (const fixture of fixtures) {
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
      await fixture.componentInstance.submit();
      fixture.detectChanges();
    }

    const ids = fixtures.map((fixture) =>
      (fixture.nativeElement as HTMLElement)
        .querySelector('[formcontrolname="name"]')
        ?.getAttribute('aria-describedby'),
    );
    expect(ids[0]).toBeTruthy();
    expect(ids[1]).toBeTruthy();
    expect(ids[0]).not.toBe(ids[1]);
  });
});

describe('Fecho da ficha', () => {
  it.each(['X', 'Cancelar', 'Escape'])(
    'protege alterações por guardar ao fechar com %s',
    async (action) => {
      const { fixture, component } = await setup();
      const host = fixture.nativeElement as HTMLElement;
      const closed = vi.spyOn(component.closed, 'emit');
      edit(host, 'name', 'Rascunho');
      if (action === 'Cancelar') buttonByText(host, action).click();
      else if (action === 'X')
        host.querySelector<HTMLButtonElement>('button[aria-label="Fechar"]')!.click();
      else host.querySelector('dialog')!.dispatchEvent(new Event('cancel', { cancelable: true }));
      fixture.detectChanges();
      expect(closed).not.toHaveBeenCalled();
      expect(host.querySelectorAll('dialog[open]')).toHaveLength(2);
      buttonByText(host, 'Continuar a editar').click();
      fixture.detectChanges();
      expect(host.querySelector<HTMLInputElement>('[formcontrolname="name"]')?.value).toBe(
        'Rascunho',
      );
      buttonByText(host, 'Cancelar').click();
      fixture.detectChanges();
      buttonByText(host, 'Descartar e fechar').click();
      expect(closed).toHaveBeenCalledTimes(1);
    },
  );

  it('fecha de imediato quando não houve edição', async () => {
    const { fixture, component } = await setup();
    const closed = vi.spyOn(component.closed, 'emit');
    buttonByText(fixture.nativeElement, 'Cancelar').click();
    expect(closed).toHaveBeenCalledTimes(1);
  });
});
