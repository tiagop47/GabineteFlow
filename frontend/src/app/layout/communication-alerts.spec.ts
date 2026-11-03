import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { Session } from '../core/auth';
import { ClinicApi } from '../core/clinic-api';
import { CommunicationAlerts } from './communication-alerts';

describe('Communication alerts', () => {
  const api = { communicationsHealth: vi.fn() };
  const allowed = signal(true);

  function start() {
    TestBed.configureTestingModule({
      imports: [CommunicationAlerts],
      providers: [
        provideRouter([]),
        { provide: ClinicApi, useValue: api },
        { provide: Session, useValue: { can: () => allowed(), hasModule: () => true } },
      ],
    });
    const fixture = TestBed.createComponent(CommunicationAlerts);
    fixture.detectChanges();
    return fixture;
  }

  beforeEach(() => {
    vi.resetAllMocks();
    allowed.set(true);
  });

  it('shows every warning', () => {
    api.communicationsHealth.mockReturnValue(
      of({ warnings: ['Saldo de SMS baixo: restam 3 créditos.'] }),
    );
    const fixture = start();
    expect(fixture.nativeElement.textContent).toContain('Saldo de SMS baixo');
  });

  it('stays out of the way when all is well or the status cannot be read', () => {
    api.communicationsHealth.mockReturnValue(of({ warnings: [] }));
    expect(start().nativeElement.querySelector('[role="alert"]')).toBeNull();

    TestBed.resetTestingModule();
    api.communicationsHealth.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 500 })),
    );
    expect(start().nativeElement.querySelector('[role="alert"]')).toBeNull();
  });

  it('never asks when the person cannot manage communications', () => {
    allowed.set(false);
    start();
    expect(api.communicationsHealth).not.toHaveBeenCalled();
  });
});
