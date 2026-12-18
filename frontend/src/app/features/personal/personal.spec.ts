import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { AvailabilityApi } from '../availability/availability-api';
import { Personal } from './personal';

describe('O meu gabinete', () => {
  const get = vi.fn();
  beforeEach(() => {
    get.mockReset().mockReturnValue(
      of({
        practitionerId: 'ana',
        timeZone: 'Europe/Lisbon',
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 480, endMinute: 780 }],
        closedDates: [],
        version: 1,
      }),
    );
    TestBed.configureTestingModule({
      imports: [Personal],
      providers: [provideRouter([]), { provide: AvailabilityApi, useValue: { get } }],
    });
  });
  it('dá ao líder ferramentas de trabalho e gestão reais, sem consultar horários sem perfil', () => {
    TestBed.inject(Session).user.set({
      id: 'leader',
      name: 'Líder',
      roles: ['Admin'],
      organizationRole: 'Leader',
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: [
        'Agenda.ReadTeam',
        'Appointments.Manage',
        'Patients.Manage',
        'Finance.Read',
        'Team.Manage',
        'Availability.Manage',
      ],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    const links = [...fixture.nativeElement.querySelectorAll('a')].map((link: HTMLAnchorElement) =>
      link.getAttribute('href'),
    );
    expect(links).toEqual(
      expect.arrayContaining([
        '/agenda',
        '/pacientes',
        '/caixa',
        '/funcionarios',
        '/gabinetes',
        '/horarios',
        '/configuracao',
      ]),
    );
    expect(get).not.toHaveBeenCalled();
  });
  it('mostra o horário pessoal e ferramentas autorizadas sem dar gestão ou finanças ao funcionário', () => {
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Ana',
      roles: ['Practitioner'],
      practitionerId: 'ana',
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: ['Agenda.ReadOwn', 'Availability.ReadOwn', 'Appointments.Manage'],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.textContent).toContain('08:00–13:00');
    expect(get).toHaveBeenCalledExactlyOnceWith('ana');
    for (const path of [
      '/caixa',
      '/funcionarios',
      '/gabinetes',
      '/configuracao',
      '/minhas-comunicacoes',
    ])
      expect(html.querySelector(`a[href="${path}"]`)).toBeNull();
  });
  it('mostra o fuso e as próximas ausências em linguagem corrente, sem códigos técnicos', () => {
    get.mockReturnValue(
      of({
        practitionerId: 'ana',
        timeZone: 'Europe/Lisbon',
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 480, endMinute: 780 }],
        closedDates: ['2099-12-25', '2099-01-02'],
        version: 1,
      }),
    );
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Ana',
      roles: ['Practitioner'],
      practitionerId: 'ana',
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: ['Agenda.ReadOwn', 'Availability.ReadOwn'],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Hora de Lisboa');
    expect(text).toContain('Próximas ausências: 02/01/2099 · 25/12/2099');
    expect(text).not.toContain('Europe/Lisbon');
    expect(text).not.toContain('2099-12-25');
  });
  it('não oferece Configuração a quem gere horários sem ser administrador', () => {
    TestBed.inject(Session).user.set({
      id: 'manager',
      name: 'Gestora',
      roles: ['Employee'],
      practitionerId: 'ana',
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: [
        'Agenda.ReadOwn',
        'Availability.ReadOwn',
        'Availability.Manage',
        'Appointments.Manage',
      ],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector('a[href="/horarios"]')).not.toBeNull();
    expect(html.querySelector('a[href="/configuracao"]')).toBeNull();
  });
  it('mostra esqueletos anunciados enquanto carrega o horário', () => {
    get.mockReturnValue(new Subject());
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Ana',
      roles: ['Practitioner'],
      practitionerId: 'ana',
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: ['Agenda.ReadOwn', 'Availability.ReadOwn', 'Appointments.Manage'],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelectorAll('gf-skeleton').length).toBe(15);
    expect(html.querySelector('.sr-only[role="status"]')?.textContent).toContain(
      'A carregar o seu horário',
    );
    fixture.destroy();
  });
  it('repete a consulta do horário depois de uma falha', async () => {
    get.mockReturnValueOnce(throwError(() => new Error('Falha'))).mockReturnValueOnce(
      of({
        practitionerId: 'ana',
        timeZone: 'Europe/Lisbon',
        enforced: true,
        windows: [{ dayOfWeek: 1, startMinute: 480, endMinute: 780 }],
        closedDates: [],
        version: 1,
      }),
    );
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Ana',
      roles: ['Practitioner'],
      practitionerId: 'ana',
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: ['Agenda.ReadOwn', 'Availability.ReadOwn', 'Appointments.Manage'],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const retry = html.querySelector<HTMLButtonElement>('gf-alert button');
    expect(retry?.textContent).toContain('Tentar novamente');

    retry!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(get).toHaveBeenCalledTimes(2);
    expect(html.textContent).toContain('08:00–13:00');
    // O botão de retry desaparece com o alerta: o foco regressa à secção recuperada.
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(document.activeElement).toBe(html.querySelector('#my-schedule'));
  });
  it('explica a associação em falta e não gera pedidos de disponibilidade inválidos', () => {
    TestBed.inject(Session).user.set({
      id: 'employee',
      name: 'Ana',
      roles: ['Practitioner'],
      staffProfileRequired: true,
      clinicId: 'clinic',
      clinicName: 'Principal',
      timeZone: 'Europe/Lisbon',
      capabilities: [],
    });
    const fixture = TestBed.createComponent(Personal);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Peça ao líder');
    expect(get).not.toHaveBeenCalled();
  });
});
