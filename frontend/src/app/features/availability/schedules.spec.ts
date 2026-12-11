import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { firstValueFrom, of, Subject, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Availability, AvailabilityApi } from './availability-api';
import { Schedules } from './schedules';

const schedule: Availability = {
  practitionerId: 'p1',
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

describe('Horários', () => {
  const api = { practitioners: vi.fn() };
  const availability = { get: vi.fn(), update: vi.fn() };
  const offline = () =>
    throwError(
      () =>
        new HttpErrorResponse({
          status: 0,
          statusText: 'Network error',
          url: '/api/practitioners',
        }),
    );

  beforeEach(() => {
    vi.resetAllMocks();
    availability.get.mockReturnValue(of(schedule));
    TestBed.configureTestingModule({
      imports: [Schedules],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        { provide: AvailabilityApi, useValue: availability },
      ],
    });
  });

  async function start() {
    const fixture = TestBed.createComponent(Schedules);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  const button = (root: HTMLElement, label: string) =>
    Array.from(root.querySelectorAll('button')).find((b) => b.textContent?.includes(label))!;

  it('foca e desloca a página para o título do horário ao escolher um funcionário', async () => {
    const scroll = vi.fn();
    const original = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'scrollIntoView');
    Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', {
      configurable: true,
      value: scroll,
    });
    try {
      api.practitioners.mockReturnValue(of([{ id: 'p1', name: 'Ana', active: true }]));
      const fixture = await start();
      const root = fixture.nativeElement as HTMLElement;
      button(root, 'Ana').click();
      fixture.detectChanges();
      await fixture.whenStable();

      const heading = root.querySelector('#availability-heading');
      expect(heading?.textContent).toContain('Horário de Ana');
      expect(document.activeElement).toBe(heading);
      expect(scroll.mock.contexts).toContain(heading);
    } finally {
      if (original) Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', original);
      else Reflect.deleteProperty(HTMLElement.prototype, 'scrollIntoView');
    }
  });

  it('num erro de leitura não apresenta o gabinete como vazio e permite repetir', async () => {
    api.practitioners.mockReturnValueOnce(offline());
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Não foi possível contactar o gabinete');
    expect(element.textContent).not.toContain('Ainda não existem perfis de agenda');
    expect(element.querySelector('[role="alert"]')).not.toBeNull();

    api.practitioners.mockReturnValueOnce(of([{ id: 'p1', name: 'Ana', active: true }]));
    button(element, 'Tentar novamente').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.practitioners).toHaveBeenCalledTimes(2);
    expect(element.textContent).not.toContain('Não foi possível contactar o gabinete');
    expect(element.textContent).toContain('Ana');
  });

  it('mostra a mensagem de gabinete vazio só quando a leitura realmente não tem perfis', async () => {
    api.practitioners.mockReturnValueOnce(of([]));
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Ainda não existem perfis de agenda');
    expect(element.querySelector('[role="alert"]')).toBeNull();
  });

  it('durante a leitura anuncia a carga e mostra marcadores sem estado vazio', async () => {
    api.practitioners.mockReturnValueOnce(new Subject<never>());
    const fixture = TestBed.createComponent(Schedules);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('h1')?.textContent).toContain('Horários');
    expect(element.querySelector('[role="status"]')?.textContent).toContain(
      'A carregar funcionários.',
    );
    expect(element.querySelector('[data-testid="schedules-loading"] gf-skeleton')).not.toBeNull();
    expect(element.textContent).not.toContain('Ainda não existem perfis de agenda');
    expect(element.textContent).not.toMatch(/GESTÃO DO GABINETE/);
  });

  it('não substitui o profissional enquanto o horário tem alterações por guardar', async () => {
    api.practitioners.mockReturnValueOnce(
      of([
        { id: 'p1', name: 'Ana', active: true },
        { id: 'p2', name: 'Bruno', active: true },
      ]),
    );
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;

    button(element, 'Ana').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.textContent).toContain('Horário de Ana');

    button(element, 'Preencher dias úteis').click();
    fixture.detectChanges();
    button(element, 'Bruno').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toContain('ainda não foram guardadas');
    expect(element.textContent).toContain('Horário de Ana');
    expect(document.activeElement).toBe(button(element, 'Continuar a editar'));
    expect(button(element, 'Descartar e trocar').classList).toContain('border-danger');

    button(element, 'Descartar e trocar').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).not.toContain('ainda não foram guardadas');
    expect(element.textContent).toContain('Horário de Bruno');
  });

  it('pede confirmação para sair dos horários e permite continuar a editar', async () => {
    api.practitioners.mockReturnValue(of([{ id: 'p1', name: 'Ana', active: true }]));
    const fixture = await start();
    const root = fixture.nativeElement as HTMLElement;
    button(root, 'Ana').click();
    await fixture.whenStable();
    fixture.detectChanges();
    button(root, 'Preencher dias úteis').click();
    fixture.detectChanges();
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);

    const keep = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    expect(root.querySelector('dialog')?.textContent).toContain('Se sair dos horários');
    button(root, 'Continuar a editar').click();
    expect(await keep).toBe(false);
    fixture.detectChanges();
    expect(fixture.componentInstance.hasUnsavedChanges()).toBe(true);

    const discard = firstValueFrom(fixture.componentInstance.requestLeaveConfirmation());
    fixture.detectChanges();
    button(root, 'Descartar e sair').click();
    expect(await discard).toBe(true);
  });

  it('troca de profissional sem diálogo quando o horário não foi tocado', async () => {
    api.practitioners.mockReturnValueOnce(
      of([
        { id: 'p1', name: 'Ana', active: true },
        { id: 'p2', name: 'Bruno', active: true },
      ]),
    );
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;

    button(element, 'Ana').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    button(element, 'Bruno').click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).not.toContain('ainda não foram guardadas');
    expect(element.textContent).toContain('Horário de Bruno');
  });

  it('mostra ligação para gerir funcionários no estado vazio apenas a quem pode gerir a equipa', async () => {
    api.practitioners.mockReturnValue(of([]));
    const session = TestBed.inject(Session);
    session.user.set({
      id: 'u-leader',
      name: 'Líder',
      clinicId: 'c1',
      clinicName: 'Gabinete Central',
      organizationRole: 'Leader',
      roles: ['Admin'],
      capabilities: ['Availability.Manage', 'Team.Manage'],
      timeZone: 'Europe/Lisbon',
      activeModules: [],
      mustChangePassword: false,
      staffProfileRequired: false,
    });
    const fixture = await start();
    const element = fixture.nativeElement as HTMLElement;
    const link = element.querySelector<HTMLAnchorElement>('a[href="/funcionarios"]');
    expect(link).not.toBeNull();
    expect(link?.textContent).toContain('Gerir funcionários');

    session.user.set({
      ...session.user()!,
      organizationRole: 'Member',
      capabilities: ['Availability.Manage'],
    });
    fixture.detectChanges();
    expect(element.querySelector('a[href="/funcionarios"]')).toBeNull();
  });
});
