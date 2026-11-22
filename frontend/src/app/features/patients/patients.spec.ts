import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, Subject, of, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { PagedResult, Patient, User } from '../../core/models';
import { Patients } from './patients';

const empty: PagedResult<Patient> = {
  items: [],
  page: 1,
  pageSize: 10,
  totalCount: 0,
  totalPages: 1,
};

function userWith(roles: string[]): User {
  return {
    id: 'user-1',
    name: 'Utilizador de teste',
    roles,
    clinicId: 'clinic-1',
    clinicName: 'Gabinete Central',
    timeZone: 'Europe/Lisbon',
  };
}

function setup(
  patientsPage: (
    query: string,
    page: number,
    pageSize: number,
    archived?: boolean,
  ) => Observable<PagedResult<Patient>>,
  roles: string[] = ['Reception'],
) {
  const load = vi.fn(patientsPage);
  const session = {
    user: signal<User | null>(userWith(roles)),
    can: () => true,
    isAdmin: () => roles.includes('Admin'),
    timeZone: () => 'Europe/Lisbon',
  };
  TestBed.configureTestingModule({
    imports: [Patients],
    providers: [
      provideRouter([]),
      { provide: Session, useValue: session },
      {
        provide: ClinicApi,
        useValue: {
          patientsPage: load,
          capabilities: () => of({ customerRead: false }),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(Patients);
  fixture.detectChanges();
  return { fixture, load, element: fixture.nativeElement as HTMLElement };
}

describe('Lista de pacientes', () => {
  it('mostra skeleton de linhas e estado anunciado durante a carga', () => {
    const { fixture, element } = setup(() => NEVER);
    fixture.detectChanges();

    expect(element.querySelector('p.sr-only[role="status"]')?.textContent).toContain(
      'A procurar pacientes.',
    );
    const skeleton = element.querySelector('[data-testid="patients-skeleton"]');
    expect(skeleton?.getAttribute('aria-hidden')).toBe('true');
    expect(skeleton?.querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    fixture.destroy();
  });

  it('mantém a tabela enquanto pesquisa e desativa os links desde a primeira tecla', async () => {
    const result = (name: string) => ({
      ...empty,
      items: [{ id: name, name, active: true } as Patient],
      totalCount: 1,
    });
    const pending = new Subject<PagedResult<Patient>>();
    const { fixture, element, load } = setup((query) => (query ? pending : of(result('Ana'))));
    const table = element.querySelector('table')!;
    const link = table.querySelector('a')!;
    expect(link.getAttribute('href')).toBe('/pacientes/Ana');

    const search = element.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'Bruno';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(element.querySelector('table')).toBe(table);
    expect(link.hasAttribute('href')).toBe(false);
    expect(element.querySelector('p[role="status"]')?.textContent).toContain(
      'A procurar pacientes',
    );
    expect(element.querySelector('[data-testid="patients-skeleton"]')).toBeNull();

    await new Promise((resolve) => setTimeout(resolve, 300));
    fixture.detectChanges();
    expect(load).toHaveBeenLastCalledWith('Bruno', 1, 10, false);
    expect(table.getAttribute('aria-busy')).toBe('true');
    pending.next(result('Bruno'));
    fixture.detectChanges();
    expect(table.querySelector('a')?.getAttribute('href')).toBe('/pacientes/Bruno');
    expect(table.getAttribute('aria-busy')).toBe('false');
  });

  it('mostra o erro num alerta e volta a pedir ao tentar novamente', () => {
    const { fixture, element, load } = setup(() => throwError(() => new Error('Falha de rede')));
    fixture.detectChanges();

    const alert = element.querySelector('gf-alert [role="alert"]');
    expect(alert?.textContent).toBeTruthy();
    const retry = Array.from(element.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    )!;
    const calls = load.mock.calls.length;
    retry.click();
    fixture.detectChanges();
    expect(load.mock.calls.length).toBe(calls + 1);
    fixture.destroy();
  });

  it('distingue a lista vazia da pesquisa sem resultados', async () => {
    const { fixture, element } = setup(() => of(empty));
    fixture.detectChanges();

    expect(element.querySelector('gf-empty-state')?.textContent).toContain(
      'A primeira ficha começa aqui.',
    );
    expect(element.textContent).toContain('Criar paciente');

    const input = element.querySelector<HTMLInputElement>('input[type="search"]')!;
    input.value = 'Paciente inexistente';
    input.dispatchEvent(new Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 300));
    fixture.detectChanges();

    const state = element.querySelector('gf-empty-state')?.textContent ?? '';
    expect(state).toContain('Não encontrámos esse paciente.');
    expect(state).toContain('Experimente outro nome ou NIF.');
    expect(element.textContent).not.toContain('Criar paciente');
    fixture.destroy();
  });

  it('oculta o filtro «Arquivados» para quem não é administrador', () => {
    const { fixture, element, load } = setup(() => of(empty), ['Reception']);
    fixture.detectChanges();

    const toggle = Array.from(element.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Arquivados'),
    );
    expect(toggle).toBeUndefined();
    expect(load).toHaveBeenCalledWith('', 1, 10, false);
    fixture.destroy();
  });

  it('permite ao administrador alternar o filtro «Arquivados» e mostra badge e estado vazio próprios', () => {
    const archivedPatient: Patient = {
      id: 'pat-arch-1',
      name: 'Joana Teste',
      email: null,
      phone: '+351910000111',
      taxNumber: null,
      active: false,
      isArchived: true,
      version: 2,
    };
    const activePatient: Patient = {
      id: 'pat-act-1',
      name: 'Carlos Teste',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 1,
    };
    const { fixture, element, load } = setup(
      (_query, _page, _size, archived) =>
        of({
          items: archived ? [archivedPatient] : [activePatient],
          page: 1,
          pageSize: 10,
          totalCount: 1,
          totalPages: 1,
        }),
      ['Admin'],
    );
    fixture.detectChanges();

    // Absent isArchived is treated as false (no Arquivado badge in active list).
    expect(element.textContent).toContain('Carlos Teste');
    expect(element.querySelector('tbody')?.textContent).not.toContain('Arquivado');
    expect(element.querySelector('tbody gf-badge')).toBeNull();

    const toggle = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(
      (button) => button.textContent?.includes('Arquivados'),
    )!;
    expect(toggle).toBeDefined();
    expect(toggle.getAttribute('aria-pressed')).toBe('false');

    toggle.click();
    fixture.detectChanges();

    expect(toggle.getAttribute('aria-pressed')).toBe('true');
    expect(load).toHaveBeenLastCalledWith('', 1, 10, true);
    expect(element.textContent).toContain('Joana Teste');
    expect(element.textContent).toContain('Arquivado');

    toggle.click();
    fixture.detectChanges();

    expect(toggle.getAttribute('aria-pressed')).toBe('false');
    expect(load).toHaveBeenLastCalledWith('', 1, 10, false);
    fixture.destroy();
  });

  it('mostra estado vazio específico quando não existem clientes arquivados', () => {
    const { fixture, element } = setup(() => of(empty), ['Admin']);
    fixture.detectChanges();

    const toggle = Array.from(element.querySelectorAll<HTMLButtonElement>('button')).find(
      (button) => button.textContent?.includes('Arquivados'),
    )!;
    toggle.click();
    fixture.detectChanges();

    const state = element.querySelector('gf-empty-state')?.textContent ?? '';
    expect(state).toContain('Sem clientes arquivados.');
    expect(element.textContent).not.toContain('Criar paciente');
    fixture.destroy();
  });
});
