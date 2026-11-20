import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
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

    // Reloading after 412 loads the fresher server version and allows saving.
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
    expect(element.textContent).toContain('substitui as alterações por guardar');
    reloadBtn.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    api.update.mockReturnValue(of({ ...initial, enforced: true, version: 5 }));
    element
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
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
    button('Descartar e fechar').click();
    fixture.detectChanges();
    expect(closed).toHaveBeenCalledTimes(1);
  });
});
