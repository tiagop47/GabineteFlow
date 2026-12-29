import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { of, Subject, throwError } from 'rxjs';
import { Availability, AvailabilityApi } from './availability-api';
import { AvailabilityEditor } from './availability-editor';

const initial: Availability = {
  practitionerId: 'professional-a',
  timeZone: 'Europe/Lisbon',
  enforced: false,
  windows: [],
  closedDates: [],
  version: 0,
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

describe('Horário do profissional', () => {
  const api = { get: vi.fn(), update: vi.fn() };
  beforeEach(() => {
    vi.resetAllMocks();
    api.get.mockReturnValue(of(initial));
    TestBed.configureTestingModule({
      imports: [AvailabilityEditor],
      providers: [{ provide: AvailabilityApi, useValue: api }],
    });
  });
  async function open() {
    const fixture = TestBed.createComponent(AvailabilityEditor);
    fixture.componentRef.setInput('practitioner', { id: initial.practitionerId, name: 'Ana' });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('mostra marcadores durante a leitura e usa campos do produto no formulário', async () => {
    const pending = new Subject<Availability>();
    api.get.mockReturnValue(pending);
    const fixture = TestBed.createComponent(AvailabilityEditor);
    fixture.componentRef.setInput('practitioner', { id: initial.practitionerId, name: 'Ana' });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('[role="status"]')?.textContent).toContain('A carregar horário.');
    expect(element.querySelector('[data-testid="availability-loading"]')).not.toBeNull();
    expect(element.querySelector('form')).toBeNull();

    pending.next({ ...initial, windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: 780 }] });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.querySelector('[data-testid="availability-loading"]')).toBeNull();
    const fields = Array.from(element.querySelectorAll('select, input:not([type="checkbox"])'));
    expect(fields.length).toBeGreaterThan(0);
    for (const field of fields) expect(field.classList).toContain('text-base');
  });

  it.each([
    ['18', '18:00', 1080],
    ['1800', '18:00', 1080],
    ['24', '24:00', 1440],
  ])(
    'normaliza o fim %s ao sair do campo e guarda os minutos',
    async (typed, formatted, minutes) => {
      api.get.mockReturnValue(
        of({ ...initial, windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: 780 }] }),
      );
      api.update.mockReturnValue(of({ ...initial, version: 1 }));
      const fixture = await open();
      const root = fixture.nativeElement as HTMLElement;
      const end = root.querySelector<HTMLInputElement>('#end-0')!;
      expect(end.inputMode).toBe('numeric');
      end.value = typed;
      end.dispatchEvent(new Event('input'));
      end.dispatchEvent(new Event('blur'));
      fixture.detectChanges();
      await fixture.whenStable();
      expect(end.value).toBe(formatted);

      root
        .querySelector('form')!
        .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      expect(api.update).toHaveBeenCalledWith(
        'professional-a',
        expect.objectContaining({
          windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: minutes }],
        }),
      );
    },
  );

  it('grava intervalos semanais com a versão lida e bloqueia novas gravações enquanto aguarda', async () => {
    const response = new Subject<Availability>();
    api.update.mockReturnValue(response);
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const preset = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Preencher dias úteis'),
    )!;
    preset.click();
    (element.querySelector('input[type="checkbox"]') as HTMLInputElement).click();
    fixture.detectChanges();
    await fixture.whenStable();
    element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    fixture.detectChanges();
    expect(api.update).toHaveBeenCalledWith('professional-a', {
      enforced: true,
      version: 0,
      closedDates: [],
      windows: [1, 2, 3, 4, 5].flatMap((dayOfWeek) => [
        { dayOfWeek, startMinute: 540, endMinute: 780 },
        { dayOfWeek, startMinute: 840, endMinute: 1080 },
      ]),
    });
    expect((element.querySelector('button[type="submit"]') as HTMLButtonElement).disabled).toBe(
      true,
    );
    response.next({ ...initial, enforced: true, version: 1 });
    response.complete();
    await fixture.whenStable();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Horário guardado.');
    });
  });

  it('mostra o conflito de versão e conserva os valores editados', async () => {
    api.get.mockReturnValue(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: 780 }],
        version: 3,
      }),
    );
    api.update.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 412,
            error: { title: 'O horário foi alterado por outro operador.' },
          }),
      ),
    );
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('[role="alert"]')?.textContent).toContain(
        'alterado por outra pessoa',
      );
    });
    expect(
      (element.querySelector('.window-row input[type="time"]') as HTMLInputElement).value,
    ).toBe('09:00');
    expect(api.update.mock.calls[0][1].version).toBe(3);

    // Reloading after 412 keeps proposed changes for review and allows confirming on version 4.
    api.get.mockReturnValue(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 600, endMinute: 840 }],
        version: 4,
      }),
    );
    const reloadBtn = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Atualizar dados'),
    )!;
    expect(reloadBtn).toBeDefined();
    expect(element.textContent).toContain('mantendo as alterações propostas para revisão');
    reloadBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    api.update.mockReturnValue(of({ ...initial, enforced: true, version: 5 }));
    const confirmBtn = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Confirmar e guardar horário'),
    )!;
    confirmBtn.click();
    await fixture.whenStable();
    expect(api.update.mock.calls[1][1].version).toBe(4);
  });

  it('ignora respostas do profissional anterior quando se troca de horário', async () => {
    const old = new Subject<Availability>();
    api.get
      .mockReturnValueOnce(old)
      .mockReturnValueOnce(
        of({ ...initial, practitionerId: 'professional-b', timeZone: 'Atlantic/Azores' }),
      );
    const fixture = await open();
    fixture.componentRef.setInput('practitioner', { id: 'professional-b', name: 'Bruno' });
    fixture.detectChanges();
    await fixture.whenStable();
    old.next(initial);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Horário de Bruno');
    expect(fixture.nativeElement.textContent).toContain('Atlantic/Azores');
  });

  it('fecha sem diálogo quando nada foi alterado', async () => {
    const fixture = await open();
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    const element = fixture.nativeElement as HTMLElement;
    Array.from(element.querySelectorAll('button'))
      .find((button) => button.textContent?.includes('Fechar horário'))!
      .click();
    fixture.detectChanges();
    expect(closed).toHaveBeenCalledTimes(1);
    expect(element.querySelector('gf-dialog')).toBeNull();
  });

  it('pede confirmação antes de perder alterações não guardadas', async () => {
    const fixture = await open();
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    const element = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.includes(label))!;

    button('Preencher dias úteis').click();
    fixture.detectChanges();
    button('Fechar horário').click();
    fixture.detectChanges();

    expect(closed).not.toHaveBeenCalled();
    expect(element.textContent).toContain('ainda não foram guardadas');

    button('Continuar a editar').click();
    fixture.detectChanges();
    expect(closed).not.toHaveBeenCalled();
    expect(element.textContent).not.toContain('ainda não foram guardadas');

    button('Fechar horário').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(document.activeElement).toBe(button('Continuar a editar'));
    expect(button('Descartar e fechar').classList).toContain('border-danger');
    button('Descartar e fechar').click();
    fixture.detectChanges();
    expect(closed).toHaveBeenCalledTimes(1);
  });

  it('confirma antes de substituir intervalos e associa o anular de remoções ao rascunho', async () => {
    api.get.mockReturnValue(
      of({
        ...initial,
        windows: [
          { dayOfWeek: 1, startMinute: 600, endMinute: 720 },
          { dayOfWeek: 2, startMinute: 600, endMinute: 720 },
        ],
        closedDates: ['2030-05-01'],
      }),
    );
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.includes(label));

    // Preset over existing windows asks for confirmation with a danger button and focuses Cancelar.
    button('Preencher dias úteis')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).toContain('Substituir intervalos?');
    expect(document.activeElement).toBe(button('Cancelar'));
    expect(button('Substituir intervalos')!.classList).toContain('border-danger');
    expect(element.querySelectorAll('.window-row').length).toBe(2);

    button('Substituir intervalos')!.click();
    fixture.detectChanges();
    expect(element.querySelectorAll('.window-row').length).toBe(10);
    // Replacing the grid uses confirmation only, with no undo that could wipe later edits.
    expect(button('Anular')).toBeUndefined();

    // Removing an interval shows an inline undo inside the editor that restores it.
    element.querySelector<HTMLButtonElement>('button[aria-label="Remover intervalo 1"]')!.click();
    fixture.detectChanges();
    expect(element.querySelectorAll('.window-row').length).toBe(9);
    expect(button('Anular')).toBeDefined();
    expect(element.textContent).toContain('Última remoção');
    button('Anular')!.click();
    fixture.detectChanges();
    expect(element.querySelectorAll('.window-row').length).toBe(10);
    expect(button('Anular')).toBeUndefined();

    // Editing another field invalidates the pending undo so later work cannot be overwritten.
    element.querySelector<HTMLButtonElement>('button[aria-label="Remover intervalo 1"]')!.click();
    fixture.detectChanges();
    expect(button('Anular')).toBeDefined();
    const startInput = element.querySelector<HTMLInputElement>('#start-0')!;
    startInput.value = '08:30';
    startInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(button('Anular')).toBeUndefined();

    // Removing a closed date can be undone inline; starting a save clears undo while pending and after completion.
    element
      .querySelector<HTMLButtonElement>('button[aria-label="Remover ausência de 01/05/2030"]')!
      .click();
    fixture.detectChanges();
    expect(element.querySelector('ul')?.textContent).not.toContain('01/05/2030');
    button('Anular')!.click();
    fixture.detectChanges();
    expect(element.querySelector('ul')?.textContent).toContain('01/05/2030');

    element
      .querySelector<HTMLButtonElement>('button[aria-label="Remover ausência de 01/05/2030"]')!
      .click();
    fixture.detectChanges();
    expect(button('Anular')).toBeDefined();

    const pendingSave = new Subject<Availability>();
    api.update.mockReturnValueOnce(pendingSave);
    element.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    fixture.detectChanges();
    expect(button('Anular')).toBeUndefined();

    pendingSave.next({ ...initial, version: 1, closedDates: [] });
    pendingSave.complete();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(button('Anular')).toBeUndefined();

    // Switching practitioner also clears any pending inline undo.
    api.get.mockReturnValueOnce(
      of({ ...initial, practitionerId: 'professional-b', closedDates: ['2030-06-01'] }),
    );
    element.querySelector<HTMLButtonElement>('button[aria-label="Remover intervalo 1"]')?.click();
    fixture.componentRef.setInput('practitioner', { id: 'professional-b', name: 'Bruno' });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(button('Anular')).toBeUndefined();
  });

  it('mantém o anular disponível quando a tentativa de guardar falha na validação', async () => {
    api.get.mockReturnValue(
      of({
        ...initial,
        windows: [{ dayOfWeek: 1, startMinute: 600, endMinute: 720 }],
      }),
    );
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.includes(label));

    const dateInput = element.querySelector<HTMLInputElement>('#closed-date')!;
    dateInput.value = '2101-01-01';
    dateInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button('Adicionar ausência')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('#closed-date-error')?.textContent).toContain('2000 e 2100');

    element.querySelector<HTMLButtonElement>('button[aria-label="Remover intervalo 1"]')!.click();
    fixture.detectChanges();
    expect(button('Anular')).toBeDefined();

    element.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.update).not.toHaveBeenCalled();
    expect(element.querySelector('#closed-date-error')?.textContent).toContain('2000 e 2100');
    expect(button('Anular')).toBeDefined();
  });

  it('assinala erro inline, limpa o erro do fim ao corrigir o início e aceita 24:00', async () => {
    api.get.mockReturnValue(
      of({
        ...initial,
        windows: [{ dayOfWeek: 1, startMinute: 600, endMinute: 720 }],
      }),
    );
    api.update.mockReturnValue(of({ ...initial, version: 1 }));
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const startInput = element.querySelector<HTMLInputElement>('#start-0')!;
    const endInput = element.querySelector<HTMLInputElement>('#end-0')!;
    endInput.value = '09:00';
    endInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    element.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.update).not.toHaveBeenCalled();
    expect(endInput.getAttribute('aria-invalid')).toBe('true');
    expect(endInput.getAttribute('aria-describedby')).toBe('end-error-0');
    expect(element.querySelector('#end-error-0')?.textContent).toContain('posterior');
    expect(document.activeElement).toBe(endInput);

    // Fixing start to be earlier than end clears the stale end error immediately.
    startInput.value = '08:00';
    startInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(endInput.getAttribute('aria-invalid')).toBeNull();
    expect(element.querySelector('#end-error-0')).toBeNull();

    // End 24:00 is accepted and sent as minute 1440.
    endInput.value = '24:00';
    endInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    element.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await fixture.whenStable();
    expect(api.update).toHaveBeenCalledWith(
      'professional-a',
      expect.objectContaining({
        windows: [{ dayOfWeek: 1, startMinute: 480, endMinute: 1440 }],
      }),
    );
  });

  it('valida datas de ausência ao adicionar e ao guardar, incluindo limites de ano e máximo de 400', async () => {
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const dateInput = element.querySelector<HTMLInputElement>('#closed-date')!;
    const addBtn = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Adicionar ausência'),
    )!;
    const saveBtn = element.querySelector<HTMLButtonElement>('button[type="submit"]')!;

    dateInput.value = '2101-01-01';
    dateInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    addBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(dateInput.getAttribute('aria-invalid')).toBe('true');
    expect(element.querySelector('#closed-date-error')?.textContent).toContain('2000 e 2100');
    expect(document.activeElement).toBe(dateInput);

    // Saving with the invalid pending closed date still blocks the API call.
    saveBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.update).not.toHaveBeenCalled();
    expect(element.querySelector('#closed-date-error')?.textContent).toContain('2000 e 2100');

    // Exceeding 400 closed dates on save is also rejected inline before calling the API.
    const fourHundred = Array.from({ length: 400 }, (_, i) => {
      const d = new Date(Date.UTC(2030, 0, 1 + i));
      return d.toISOString().slice(0, 10);
    });
    fixture.componentInstance['closedDates'].set(fourHundred);
    dateInput.value = '2035-01-01';
    dateInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    saveBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.update).not.toHaveBeenCalled();
    expect(element.querySelector('#closed-date-error')?.textContent).toContain('400');
  });

  it('conserva o formulário e o rascunho quando a atualização após 412 falha', async () => {
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: 780 }],
        version: 3,
      }),
    );
    api.update.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;

    const startInput = element.querySelector<HTMLInputElement>('#start-0')!;
    startInput.value = '08:30';
    startInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    element.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.textContent).toContain('Atualizar dados');
    });

    api.get.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    const reloadBtn = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Atualizar dados'),
    )!;
    reloadBtn.click();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(element.querySelector('[role="alert"]')).not.toBeNull();
    });

    // Draft remains mounted and editable after the failed refresh.
    expect(element.querySelector('form')).not.toBeNull();
    expect((element.querySelector('#start-0') as HTMLInputElement).value).toBe('08:30');
    expect(element.textContent).toContain('Atualizar dados');
  });

  it('permite tentar novamente quando a leitura inicial do horário falha', async () => {
    api.get
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(of(initial));
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const retry = Array.from(element.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retry).toBeDefined();

    retry.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.get).toHaveBeenCalledTimes(2);
    expect(element.querySelector('form')).not.toBeNull();
  });

  it('CX-117: após 412, mantém horas e ausências propostas durante a releitura e pede revisão antes de aplicar à nova versão', async () => {
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: 780 }],
        closedDates: [],
        version: 3,
      }),
    );
    api.update.mockReturnValueOnce(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 412,
            headers: new HttpHeaders({ 'X-Correlation-Id': '0HM0000000001:00000017' }),
          }),
      ),
    );
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.includes(label));

    // User proposes 08:30 start and adds closed date 2030-07-10.
    const startInput = element.querySelector<HTMLInputElement>('#start-0')!;
    startInput.value = '08:30';
    startInput.dispatchEvent(new Event('input'));
    const dateInput = element.querySelector<HTMLInputElement>('#closed-date')!;
    dateInput.value = '2030-07-10';
    dateInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button('Adicionar ausência')!.click();
    fixture.detectChanges();

    // Save hits 412.
    element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(button('Atualizar dados')).toBeDefined();
    });
    expect(element.textContent).not.toContain('substitui as alterações por guardar');
    expect(element.querySelector('gf-error-reference button')?.textContent?.trim()).toBe(
      'Copiar referência',
    );

    // Reload returns version 4 with different server data; draft must be preserved for review.
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 2, startMinute: 600, endMinute: 840 }],
        closedDates: ['2030-08-01'],
        version: 4,
      }),
    );
    button('Atualizar dados')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    // Proposed draft is kept intact!
    expect((element.querySelector('#start-0') as HTMLInputElement).value).toBe('08:30');
    expect(element.querySelector('ul')?.textContent).toContain('10/07/2030');
    // Current server version summary is displayed in warning alert for review.
    const reviewAlert = element.querySelector('gf-alert[tone="warning"]');
    expect(reviewAlert?.textContent).toContain('01/08/2030');
    expect(reviewAlert?.textContent).toContain('10:00');

    // Plain form submit must not overwrite until explicit confirm button is clicked.
    api.update.mockClear();
    element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
    expect(api.update).not.toHaveBeenCalled();

    // Clicking Confirmar e guardar horário sends version 4 with preserved proposed edits.
    api.update.mockReturnValueOnce(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 510, endMinute: 780 }],
        closedDates: ['2030-07-10'],
        version: 5,
      }),
    );
    button('Confirmar e guardar horário')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.update).toHaveBeenCalledWith(
      'professional-a',
      expect.objectContaining({
        version: 4,
        windows: [{ dayOfWeek: 1, startMinute: 510, endMinute: 780 }],
        closedDates: ['2030-07-10'],
      }),
    );
    expect(element.querySelector('gf-alert[tone="warning"]')).toBeNull();
  });

  it('CX-117: preserva o rascunho se o componente pai re-emitir o mesmo profissional durante a revisão de conflito ou edição', async () => {
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 540, endMinute: 780 }],
        closedDates: [],
        version: 3,
      }),
    );
    api.update.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })));
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    const button = (label: string) =>
      Array.from(element.querySelectorAll('button')).find((b) => b.textContent?.includes(label));

    // Edit draft and hit 412.
    const startInput = element.querySelector<HTMLInputElement>('#start-0')!;
    startInput.value = '08:30';
    startInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Re-emitting the same practitioner id during normal editing must not reset the form or refetch.
    fixture.componentRef.setInput('practitioner', {
      id: initial.practitionerId,
      name: 'Ana Silva',
    });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.get).toHaveBeenCalledTimes(1);
    expect((element.querySelector('#start-0') as HTMLInputElement).value).toBe('08:30');

    // Trigger 412 -> reload -> enter 'confirm' state.
    element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(button('Atualizar dados')).toBeDefined();
    });
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 2, startMinute: 600, endMinute: 840 }],
        closedDates: ['2030-08-01'],
        version: 4,
      }),
    );
    button('Atualizar dados')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('gf-alert[tone="warning"]')).not.toBeNull();
    expect(api.get).toHaveBeenCalledTimes(2);

    // Parent re-emits the same practitioner object while conflict() === 'confirm'.
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        enforced: true,
        windows: [{ dayOfWeek: 3, startMinute: 660, endMinute: 900 }],
        closedDates: ['2030-09-01'],
        version: 5,
      }),
    );
    fixture.componentRef.setInput('practitioner', {
      id: initial.practitionerId,
      name: 'Ana Atualizada',
    });
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.get).toHaveBeenCalledTimes(2);
    expect((element.querySelector('#start-0') as HTMLInputElement).value).toBe('08:30');
    expect(element.querySelector('gf-alert[tone="warning"]')).not.toBeNull();

    // Even if an explicit reload occurs while conflict() === 'confirm', draft is still preserved.
    (fixture.componentInstance as unknown as { reload: () => void }).reload();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.get).toHaveBeenCalledTimes(3);
    expect((element.querySelector('#start-0') as HTMLInputElement).value).toBe('08:30');
    expect(element.querySelector('gf-alert[tone="warning"]')).not.toBeNull();
  });

  it('handover: apresenta datas de ausência em formato dd/mm/aaaa e não ISO', async () => {
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        closedDates: ['2030-05-01'],
      }),
    );
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('ul')?.textContent).toContain('01/05/2030');
    expect(element.querySelector('ul')?.textContent).not.toContain('2030-05-01');
    const removeBtn = element.querySelector<HTMLButtonElement>(
      'button[aria-label="Remover ausência de 01/05/2030"]',
    );
    expect(removeBtn).not.toBeNull();
    removeBtn!.click();
    fixture.detectChanges();
    expect(element.textContent).toContain('Última remoção: ausência de 01/05/2030.');
  });

  it('não lança RangeError ao formatar uma data de ausência impossível vinda do servidor', async () => {
    api.get.mockReturnValueOnce(
      of({
        ...initial,
        closedDates: ['2026-02-30'],
      }),
    );
    const fixture = await open();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('ul')?.textContent).toContain('2026-02-30');
    fixture.detectChanges();
  });
});
