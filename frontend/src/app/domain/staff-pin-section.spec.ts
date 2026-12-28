import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { StaffPinSection } from './staff-pin-section';

@Component({
  imports: [StaffPinSection],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<gf-staff-pin-section
    [staffMemberId]="staffMemberId()"
    [memberName]="memberName()"
  />`,
})
class PinHost {
  readonly staffMemberId = signal('staff-1');
  readonly memberName = signal<string | null>('Ana Silva');
}

describe('StaffPinSection', () => {
  const originalShowModal = Object.getOwnPropertyDescriptor(
    HTMLDialogElement.prototype,
    'showModal',
  );
  const originalClose = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'close');
  let http: HttpTestingController;

  beforeAll(() => {
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.setAttribute('open', '');
      },
    });
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      configurable: true,
      value(this: HTMLDialogElement) {
        this.removeAttribute('open');
      },
    });
  });

  afterAll(() => {
    if (originalShowModal)
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
    if (originalClose) Object.defineProperty(HTMLDialogElement.prototype, 'close', originalClose);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  });

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [PinHost],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function buttonByText(root: HTMLElement, text: string): HTMLButtonElement {
    const button = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes(text),
    );
    expect(button, `button "${text}"`).toBeTruthy();
    return button!;
  }

  function setInput(input: HTMLInputElement, value: string): void {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new Event('blur'));
  }

  it('mostra texto neutro sem inventar estado de existência do PIN', () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    expect(host.textContent).toContain('PIN do tablet de assinatura');
    expect(host.textContent).toContain(
      'Defina um PIN de 4 a 8 algarismos para sair do modo assinatura.',
    );
    expect(host.textContent).toContain('Definir / alterar PIN');
    expect(host.textContent).toContain('Remover PIN');
  });

  it('valida 4 a 8 algarismos e confirmação diferente sem chamar a API', () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    buttonByText(host, 'Definir / alterar PIN').click();
    fixture.detectChanges();

    const inputs = host.querySelectorAll<HTMLInputElement>('dialog input');
    expect(inputs.length).toBe(2);
    for (const input of Array.from(inputs)) {
      expect(input.type).toBe('password');
      expect(input.getAttribute('inputmode')).toBe('numeric');
      expect(input.getAttribute('autocomplete')).toBe('off');
    }

    const [pinInput, confirmInput] = Array.from(inputs);
    const submit = host.querySelector<HTMLButtonElement>('dialog button[type="submit"]')!;

    // Too short (3 digits)
    setInput(pinInput, '123');
    setInput(confirmInput, '123');
    submit.click();
    fixture.detectChanges();
    expect(host.querySelector('dialog')?.textContent).toContain(
      'O PIN deve ter entre 4 e 8 algarismos.',
    );
    expect(pinInput.getAttribute('aria-invalid')).toBe('true');

    // Too long (9 digits)
    setInput(pinInput, '123456789');
    setInput(confirmInput, '123456789');
    submit.click();
    fixture.detectChanges();
    expect(host.querySelector('dialog')?.textContent).toContain(
      'O PIN deve ter entre 4 e 8 algarismos.',
    );

    // Non-numeric characters
    setInput(pinInput, '12ab');
    setInput(confirmInput, '12ab');
    submit.click();
    fixture.detectChanges();
    expect(host.querySelector('dialog')?.textContent).toContain(
      'O PIN deve ter entre 4 e 8 algarismos.',
    );

    // Mismatched confirmation
    setInput(pinInput, '1234');
    setInput(confirmInput, '5678');
    submit.click();
    fixture.detectChanges();
    expect(host.querySelector('dialog')?.textContent).toContain('Os PINs não coincidem.');
    expect(confirmInput.getAttribute('aria-invalid')).toBe('true');

    http.expectNone('/api/team/members/staff-1/pin');
  });

  it('guarda o PIN com PUT e fecha o diálogo com mensagem de sucesso', async () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    buttonByText(host, 'Definir / alterar PIN').click();
    fixture.detectChanges();

    const [pinInput, confirmInput] = Array.from(
      host.querySelectorAll<HTMLInputElement>('dialog input'),
    );
    setInput(pinInput, '246810');
    setInput(confirmInput, '246810');
    fixture.detectChanges();

    host.querySelector<HTMLButtonElement>('dialog button[type="submit"]')!.click();
    fixture.detectChanges();

    const req = http.expectOne('/api/team/members/staff-1/pin');
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ pin: '246810' });
    req.flush(null, { status: 204, statusText: 'No Content' });

    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.querySelector('dialog')).toBeNull();
    expect(host.querySelector('gf-alert')?.textContent).toContain('PIN de Ana Silva guardado.');
  });

  it('mostra o erro do backend em gf-alert e mantém o diálogo aberto ao guardar', async () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    buttonByText(host, 'Definir / alterar PIN').click();
    fixture.detectChanges();

    const [pinInput, confirmInput] = Array.from(
      host.querySelectorAll<HTMLInputElement>('dialog input'),
    );
    setInput(pinInput, '1234');
    setInput(confirmInput, '1234');
    fixture.detectChanges();

    host.querySelector<HTMLButtonElement>('dialog button[type="submit"]')!.click();
    fixture.detectChanges();

    const req = http.expectOne('/api/team/members/staff-1/pin');
    req.flush(
      { code: 'DomainRule', title: 'O PIN deve ter entre 4 e 8 algarismos.' },
      { status: 400, statusText: 'Bad Request' },
    );

    await fixture.whenStable();
    fixture.detectChanges();

    const dialog = host.querySelector('dialog');
    expect(dialog).not.toBeNull();
    const alert = dialog!.querySelector('gf-alert [role="alert"]');
    expect(alert?.textContent).toContain('O PIN deve ter entre 4 e 8 algarismos.');
  });

  it('pede confirmação e remove o PIN com DELETE', async () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    buttonByText(host, 'Remover PIN').click();
    fixture.detectChanges();

    const dialog = host.querySelector('dialog');
    expect(dialog).not.toBeNull();
    expect(dialog!.textContent).toContain('Ana Silva');

    buttonByText(dialog!, 'Remover PIN').click();
    fixture.detectChanges();

    const req = http.expectOne('/api/team/members/staff-1/pin');
    expect(req.request.method).toBe('DELETE');
    req.flush(null, { status: 204, statusText: 'No Content' });

    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.querySelector('dialog')).toBeNull();
    expect(host.querySelector('gf-alert')?.textContent).toContain('PIN de Ana Silva removido.');
  });

  it('mostra erro do backend em gf-alert se a remoção falhar', async () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    buttonByText(host, 'Remover PIN').click();
    fixture.detectChanges();

    const dialog = host.querySelector('dialog')!;
    buttonByText(dialog, 'Remover PIN').click();
    fixture.detectChanges();

    http
      .expectOne('/api/team/members/staff-1/pin')
      .flush({}, { status: 403, statusText: 'Forbidden' });

    await fixture.whenStable();
    fixture.detectChanges();

    const alert = host.querySelector('dialog gf-alert [role="alert"]');
    expect(alert?.textContent).toContain('Não tem permissão para esta ação.');
  });

  it('limpa o estado transitório ao mudar de funcionário', async () => {
    const fixture = TestBed.createComponent(PinHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;

    buttonByText(host, 'Remover PIN').click();
    fixture.detectChanges();
    buttonByText(host.querySelector('dialog')!, 'Remover PIN').click();
    http
      .expectOne('/api/team/members/staff-1/pin')
      .flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(host.querySelector('gf-alert')?.textContent).toContain('PIN de Ana Silva removido.');

    fixture.componentInstance.staffMemberId.set('staff-2');
    fixture.componentInstance.memberName.set('Bruno Costa');
    fixture.detectChanges();
    expect(host.querySelector('gf-alert')).toBeNull();
  });
});
