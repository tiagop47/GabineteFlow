import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Settings } from './settings';
import { ClinicApi } from '../../core/clinic-api';
import { Session } from '../../core/auth';

describe('Configuração de contas da organização', () => {
  const empty = { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 1 };
  const api = {
    workspace: vi.fn(() => of({ id: 'clinic', name: 'Gabinete', timeZone: 'Europe/Lisbon' })),
    servicesPage: vi.fn(() => of(empty)),
    practitionersPage: vi.fn(() => of(empty)),
    catalogTypes: vi.fn(() => of([])),
  };
  beforeEach(() => {
    vi.clearAllMocks();
    TestBed.configureTestingModule({
      imports: [Settings],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    TestBed.inject(Session).user.set({
      id: 'user',
      name: 'Líder',
      roles: ['Admin'],
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      timeZone: 'Europe/Lisbon',
      organizationId: 'company',
      organizationRole: 'Leader',
      capabilities: ['Team.Manage', 'Availability.Manage'],
      activeModules: ['Core'],
    });
  });
  it('apresenta criação de contas ao líder sem a lista redundante de perfis', async () => {
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('a[href="/funcionarios"]')?.textContent).toContain(
      'Criar e gerir funcionários',
    );
    expect(page.querySelector('a[href="/horarios"]')).not.toBeNull();
    expect(page.querySelector('#workspace-practitioners')).toBeNull();
    expect(api.practitionersPage).not.toHaveBeenCalled();
  });
  it('não concede criação de contas a um responsável de gabinete sem liderança', async () => {
    TestBed.inject(Session).user.update((user) => ({
      ...user!,
      organizationRole: 'Member',
      capabilities: ['Availability.Manage'],
    }));
    const fixture = TestBed.createComponent(Settings);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('a[href="/funcionarios"]')).toBeNull();
    expect(page.textContent).toContain('pertencem ao líder da organização');
  });
});
