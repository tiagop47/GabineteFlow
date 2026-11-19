import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { AvailabilityApi } from '../availability/availability-api';
import { OnlineBookingApi } from './online-booking-api';
import { OnlineBookingSettingsPage } from './online-booking-settings';

describe('Preparar a marcação online', () => {
  const readiness = vi.fn();
  const saveSettings = vi.fn();
  beforeEach(() => {
    vi.resetAllMocks();
    TestBed.configureTestingModule({
      imports: [OnlineBookingSettingsPage],
      providers: [
        { provide: ClinicApi, useValue: { services: () => of([]) } },
        {
          provide: OnlineBookingApi,
          useValue: {
            readiness,
            saveSettings,
            settings: () =>
              of({
                enabled: true,
                slug: 'teste',
                minNoticeHours: 0,
                maxDaysAhead: 30,
                serviceIds: [],
                intro: null,
                version: 1,
              }),
          },
        },
        {
          provide: AvailabilityApi,
          useValue: {
            get: () =>
              of({
                practitionerId: 'ana',
                timeZone: 'Europe/Lisbon',
                enforced: false,
                windows: [],
                closedDates: [],
                version: 0,
              }),
          },
        },
      ],
    });
  });
  it('impede ativação sem disponibilidade e permite configurar o funcionário no próprio ecrã', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [], unavailablePractitioners: [{ id: 'ana', name: 'Ana' }] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('A página não tem profissionais disponíveis');
    const save = root.querySelector('button[type="submit"]') as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    const configure = Array.from(root.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Ana'),
    )!;
    configure.click();
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(root.textContent).toContain('Horário de Ana');
    expect(root.querySelector('form form')).toBeNull();
    expect(saveSettings).not.toHaveBeenCalled();
    fixture.destroy();
  });
  it('permite guardar quando a equipa tem horário publicado', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(
      (fixture.nativeElement.querySelector('button[type="submit"]') as HTMLButtonElement).disabled,
    ).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('1 profissional(is)');
    fixture.destroy();
  });

  it('guarda o aviso público e retira o aviso de configuração em falta após sucesso', async () => {
    readiness.mockReturnValue(
      of({ bookablePractitioners: [{ id: 'ana', name: 'Ana' }], unavailablePractitioners: [] }),
    );
    const privacyNotice = 'Responsável: Gabinete de teste.';
    saveSettings.mockReturnValue(of({ privacyNotice, version: 2, slug: 'teste', enabled: true }));
    const fixture = TestBed.createComponent(OnlineBookingSettingsPage);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('O gabinete ainda não publicou um aviso de privacidade.');
    const field = root.querySelector(
      'textarea[formcontrolname="privacyNotice"]',
    ) as HTMLTextAreaElement;
    field.value = privacyNotice;
    field.dispatchEvent(new Event('input'));
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(saveSettings).toHaveBeenCalledWith(
      expect.objectContaining({ privacyNotice, version: 1 }),
    );
    expect(root.textContent).not.toContain(
      'O gabinete ainda não publicou um aviso de privacidade.',
    );
    fixture.destroy();
  });
});
