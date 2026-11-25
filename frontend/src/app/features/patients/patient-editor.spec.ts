import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError, type Observable } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { Patient } from '../../core/models';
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
  name: 'Paciente teste',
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

function button(host: HTMLElement, label: string): HTMLButtonElement {
  return Array.from(host.querySelectorAll('button')).find(
    (el) => el.textContent?.trim() === label,
  )!;
}

describe('Data de nascimento na ficha', () => {
  it('permite criar um paciente sem XD com data opcional', async () => {
    const { component, api } = await setup();
    component['form'].patchValue({ name: 'Paciente teste', birthDate: '2000-02-29' });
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

  it('bloqueia a submissão enquanto a consulta inicial carrega e envia a versão atualizada do servidor', async () => {
    const pending = new Subject<Patient>();
    const { fixture, api, component } = await setup(record, pending);
    const host = fixture.nativeElement as HTMLElement;

    const submitBtn = button(host, 'A consultar a data…');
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
        birthDate: '1988-04-12',
      }),
    );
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
    expect(button(host, 'Guardar alterações').disabled).toBe(true);
    await component.submit();
    expect(api.updatePatient).not.toHaveBeenCalled();

    button(host, choice).click();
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
    edit(host, 'name', 'Paciente teste');

    const submit = button(host, 'Criar paciente');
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
      'Paciente teste',
    );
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
    edit(fixture.nativeElement, 'name', 'Paciente teste');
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
      if (action === 'Cancelar') button(host, action).click();
      else if (action === 'X')
        host.querySelector<HTMLButtonElement>('button[aria-label="Fechar"]')!.click();
      else host.querySelector('dialog')!.dispatchEvent(new Event('cancel', { cancelable: true }));
      fixture.detectChanges();
      expect(closed).not.toHaveBeenCalled();
      expect(host.querySelectorAll('dialog[open]')).toHaveLength(2);
      button(host, 'Continuar a editar').click();
      fixture.detectChanges();
      expect(host.querySelector<HTMLInputElement>('[formcontrolname="name"]')?.value).toBe(
        'Rascunho',
      );
      button(host, 'Cancelar').click();
      fixture.detectChanges();
      button(host, 'Descartar e fechar').click();
      expect(closed).toHaveBeenCalledTimes(1);
    },
  );

  it('fecha de imediato quando não houve edição', async () => {
    const { fixture, component } = await setup();
    const closed = vi.spyOn(component.closed, 'emit');
    button(fixture.nativeElement, 'Cancelar').click();
    expect(closed).toHaveBeenCalledTimes(1);
  });
});
