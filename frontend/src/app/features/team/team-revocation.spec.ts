import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, Subject } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { TeamApi, TeamMember } from '../../core/team-api';
import { Team } from './team';
import { ToastService } from '../../shared/ui/toast';

const member: TeamMember = {
  id: 'member-a',
  userId: 'user-a',
  username: 'sofia',
  name: 'Sofia',
  active: true,
  transferBufferMinutes: 0,
  version: 1,
  assignments: [
    {
      establishmentId: 'clinic-a',
      establishmentName: 'Gabinete de teste',
      role: 'Practitioner',
      active: true,
      practitionerId: 'profile-a',
      version: 3,
    },
  ],
};

describe('Equipa: confirmação de revogação', () => {
  const api = {
    ensureLeaderMember: vi.fn(),
    list: vi.fn(),
    establishments: vi.fn(),
    agendaProfiles: vi.fn(),
    revoke: vi.fn(),
  };
  const originalShowModal = Object.getOwnPropertyDescriptor(
    HTMLDialogElement.prototype,
    'showModal',
  );

  beforeEach(() => {
    vi.resetAllMocks();
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value: vi.fn(),
    });
    api.ensureLeaderMember.mockReturnValue(of({}));
    api.list.mockReturnValue(of({ items: [member], page: 1, totalPages: 1 }));
    api.establishments.mockReturnValue(of([]));
    api.agendaProfiles.mockReturnValue(of([]));
    api.revoke.mockReturnValue(of(undefined));
    TestBed.configureTestingModule({
      imports: [Team],
      providers: [
        provideRouter([]),
        { provide: TeamApi, useValue: api },
        { provide: Auth, useValue: {} },
        {
          provide: Session,
          useValue: {
            user: signal({ id: 'leader', clinicId: 'clinic-a' }),
            contextEpoch: signal(0),
          },
        },
        { provide: ClinicApi, useValue: { practitioners: () => of([]) } },
      ],
    });
  });

  afterEach(() => {
    if (originalShowModal)
      Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalShowModal);
    else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  });

  async function open() {
    const fixture = TestBed.createComponent(Team);
    await fixture.whenStable();
    fixture.componentInstance['select'](member);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    page.querySelector<HTMLButtonElement>('.assignment button')!.click();
    fixture.detectChanges();
    return { fixture, page };
  }

  function action(page: HTMLElement, label: string) {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('gf-dialog button')).find(
      (button) => button.textContent?.trim() === label,
    )!;
  }

  it('identifica pessoa e gabinete e permite cancelar sem escrever', async () => {
    const { fixture, page } = await open();
    expect(api.revoke).not.toHaveBeenCalled();
    expect(page.querySelector('gf-dialog')?.textContent).toContain('Sofia');
    expect(page.querySelector('gf-dialog')?.textContent).toContain('Gabinete de teste');
    action(page, 'Manter acesso').click();
    fixture.detectChanges();
    expect(page.querySelector('gf-dialog')).toBeNull();
    expect(api.revoke).not.toHaveBeenCalled();
    expect(fixture.componentInstance['selected']()?.id).toBe(member.id);
  });

  it('revoga apenas depois de confirmar, com a versão da associação escolhida', async () => {
    const { fixture, page } = await open();
    expect(api.revoke).not.toHaveBeenCalled();
    action(page, 'Revogar acesso').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.revoke).toHaveBeenCalledExactlyOnceWith(member, member.assignments[0]);
    expect(page.querySelector('gf-dialog')).toBeNull();
    const toast = TestBed.inject(ToastService);
    expect(
      toast
        .toasts()
        .map((t) => t.message)
        .join(' '),
    ).toContain('Acesso revogado');
  });

  it('bloqueia cliques repetidos e mantém o erro no diálogo sem repetir a escrita', async () => {
    const response = new Subject<void>();
    api.revoke.mockReturnValue(response);
    const { fixture, page } = await open();
    const confirm = action(page, 'Revogar acesso');
    confirm.click();
    confirm.click();
    fixture.detectChanges();
    expect(confirm.disabled).toBe(true);
    expect(api.revoke).toHaveBeenCalledTimes(1);
    response.error(new HttpErrorResponse({ status: 412 }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('gf-dialog [role="alert"]')).not.toBeNull();
    expect(fixture.componentInstance['selected']()?.id).toBe(member.id);
    expect(api.revoke).toHaveBeenCalledTimes(1);
    action(page, 'Manter acesso').click();
    fixture.detectChanges();
    expect(page.querySelector('gf-dialog')).toBeNull();
  });
});
