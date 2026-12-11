import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { NEVER, Observable, Subject, of, throwError } from 'rxjs';
import { Auth, Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { PagedResult, Patient, User } from '../../core/models';
import { ScreenLock } from '../../core/screen-lock';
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

@Component({ template: 'Ficha de cliente', changeDetection: ChangeDetectionStrategy.OnPush })
class PatientDetailStub {}

function configureList(
  patientsPage: (
    query: string,
    page: number,
    pageSize: number,
    archived?: boolean,
  ) => Observable<PagedResult<Patient>>,
  roles: string[] = ['Reception'],
) {
  const load = vi.fn(patientsPage);
  TestBed.configureTestingModule({
    imports: [Patients],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([
        { path: 'pacientes', component: Patients },
        { path: 'pacientes/:id', component: PatientDetailStub },
        { path: 'bloqueado', component: PatientDetailStub },
      ]),
      {
        provide: ClinicApi,
        useValue: {
          patientsPage: load,
          capabilities: () => of({ customerRead: false }),
        },
      },
    ],
  });
  const session = TestBed.inject(Session);
  const user = userWith(roles);
  session.user.set(user);
  session.establishmentId.set(user.clinicId);
  return load;
}

function setup(patientsPage: Parameters<typeof configureList>[0], roles?: string[]) {
  const load = configureList(patientsPage, roles);
  const fixture = TestBed.createComponent(Patients);
  fixture.detectChanges();
  return { fixture, load, element: fixture.nativeElement as HTMLElement };
}

function searchInput(harness: RouterTestingHarness): HTMLInputElement {
  return harness.routeNativeElement!.querySelector<HTMLInputElement>('input[type="search"]')!;
}

function enterSearch(harness: RouterTestingHarness, value: string): void {
  const input = searchInput(harness);
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

async function openSecondPageOfSearch() {
  const load = configureList((_query, page) =>
    of({
      ...empty,
      items: [{ id: 'ficha', name: 'Cliente fictício', active: true } as Patient],
      page,
      totalCount: 20,
      totalPages: 2,
    }),
  );
  const harness = await RouterTestingHarness.create('/pacientes');
  enterSearch(harness, 'Cliente fictício');
  await vi.waitFor(() => {
    harness.detectChanges();
    expect(load).toHaveBeenLastCalledWith('Cliente fictício', 1, 10, false);
  });
  const next = Array.from(
    harness.routeNativeElement!.querySelectorAll('gf-pagination button'),
  ).find((button) => button.textContent?.trim() === 'Seguinte') as HTMLButtonElement;
  next.click();
  harness.detectChanges();
  expect(load).toHaveBeenLastCalledWith('Cliente fictício', 2, 10, false);
  return { harness, load };
}

describe('Lista de clientes', () => {
  it('mostra skeleton de linhas e estado anunciado durante a carga', () => {
    const { fixture, element } = setup(() => NEVER);
    fixture.detectChanges();

    expect(element.querySelector('p.sr-only[role="status"]')?.textContent).toContain(
      'A procurar clientes.',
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
    expect(element.querySelector('p[role="status"]')?.textContent).toContain('A procurar clientes');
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
    expect(element.textContent).toContain('Criar cliente');

    const input = element.querySelector<HTMLInputElement>('input[type="search"]')!;
    input.value = 'Cliente inexistente';
    input.dispatchEvent(new Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 300));
    fixture.detectChanges();

    const state = element.querySelector('gf-empty-state')?.textContent ?? '';
    expect(state).toContain('Não encontrámos esse cliente.');
    expect(state).toContain('Experimente outro nome, telemóvel ou NIF.');
    const create = Array.from(element.querySelectorAll('gf-empty-state button')).find((button) =>
      button.textContent?.includes('Criar cliente com «Cliente inexistente»'),
    ) as HTMLButtonElement;
    create.click();
    fixture.detectChanges();
    expect(
      element.querySelector<HTMLInputElement>('dialog input[formcontrolname="name"]')?.value,
    ).toBe('Cliente inexistente');
    fixture.destroy();
  });

  it('preenche o telefone de uma pesquisa numérica ao usar Novo cliente', async () => {
    const { fixture, element } = setup(() => of(empty));
    const input = element.querySelector<HTMLInputElement>('input[type="search"]')!;
    input.value = '+44 7700900123';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    const create = Array.from(element.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Novo cliente'),
    )!;
    create.click();
    fixture.detectChanges();
    expect(
      element.querySelector<HTMLInputElement>('dialog input[formcontrolname="phone"]')?.value,
    ).toBe('7700900123');
    expect(
      element.querySelector<HTMLSelectElement>('dialog select[formcontrolname="countryCode"]')
        ?.value,
    ).toBe('+44');
    expect(
      element.querySelector<HTMLInputElement>('dialog input[formcontrolname="name"]')?.value,
    ).toBe('');
  });

  it.each([
    ['912 345 678', '+351', '912345678', ''],
    ['00351 912345678', '+351', '912345678', ''],
    ['212345678', '+351', '', '212345678'],
    ['501 234 567', '+351', '', '501234567'],
    ['12345', '+351', '', ''],
    ['712345678', '+351', '', ''],
  ])(
    'classifica a pesquisa numérica «%s» em telemóvel, NIF ou vazio sem confundir NIF com telemóvel',
    (query, expectedCode, expectedPhone, expectedTaxNumber) => {
      const { fixture, element } = setup(() => of(empty));
      const input = element.querySelector<HTMLInputElement>('input[type="search"]')!;
      input.value = query;
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      const create = Array.from(element.querySelectorAll('button')).find((button) =>
        button.textContent?.includes('Novo cliente'),
      )!;
      create.click();
      fixture.detectChanges();
      expect(
        element.querySelector<HTMLInputElement>('dialog input[formcontrolname="name"]')?.value,
      ).toBe('');
      expect(
        element.querySelector<HTMLSelectElement>('dialog select[formcontrolname="countryCode"]')
          ?.value,
      ).toBe(expectedCode);
      expect(
        element.querySelector<HTMLInputElement>('dialog input[formcontrolname="phone"]')?.value,
      ).toBe(expectedPhone);
      expect(
        element.querySelector<HTMLInputElement>('dialog input[formcontrolname="taxNumber"]')?.value,
      ).toBe(expectedTaxNumber);
      fixture.destroy();
    },
  );

  it('recupera pesquisa e página ao voltar da ficha, sem as guardar no URL', async () => {
    const { harness, load } = await openSecondPageOfSearch();
    const router = TestBed.inject(Router);
    router.initialNavigation();
    const location = TestBed.inject(Location);
    expect(location.path()).toBe('/pacientes');
    const link = harness.routeNativeElement!.querySelector<HTMLAnchorElement>('tbody a')!;
    expect(link.getAttribute('href')).toBe('/pacientes/ficha');
    await harness.navigateByUrl('/pacientes/ficha');
    expect(location.path()).toBe('/pacientes/ficha');
    location.back();
    await vi.waitFor(() => expect(router.url).toBe('/pacientes'));
    harness.detectChanges();
    expect(location.path()).toBe('/pacientes');
    expect(searchInput(harness).value).toBe('Cliente fictício');
    expect(harness.routeNativeElement!.querySelector('gf-pagination')?.textContent).toContain(
      'Página 2 de 2',
    );
    expect(load).toHaveBeenLastCalledWith('Cliente fictício', 2, 10, false);
    expect(JSON.stringify(location.getState())).not.toContain('Cliente fictício');
    expect(JSON.stringify(localStorage)).not.toContain('Cliente fictício');
    expect(JSON.stringify(sessionStorage)).not.toContain('Cliente fictício');
  });

  it.each(['ao terminar a sessão', 'ao bloquear o ecrã'])(
    'esquece a pesquisa da lista %s, mesmo a partir da ficha',
    async (action) => {
      const { harness, load } = await openSecondPageOfSearch();
      const link = harness.routeNativeElement!.querySelector<HTMLAnchorElement>('tbody a')!;
      await harness.navigateByUrl(link.getAttribute('href')!);
      const session = TestBed.inject(Session);
      const user = session.user()!;
      const http = TestBed.inject(HttpTestingController);
      const screenLock = TestBed.inject(ScreenLock);
      const transition =
        action === 'ao bloquear o ecrã' ? screenLock.lock() : TestBed.inject(Auth).logout();
      http.expectOne('/api/auth/logout').flush(null);
      await transition;
      expect(session.user()).toBeNull();
      if (action === 'ao bloquear o ecrã') {
        expect(screenLock.read()?.returnUrl).toBe('/pacientes/ficha');
        screenLock.clear();
      }

      session.establishmentId.set(user.clinicId);
      session.user.set(user);
      await harness.navigateByUrl('/pacientes');
      expect(searchInput(harness).value).toBe('');
      expect(load).toHaveBeenLastCalledWith('', 1, 10, false);
    },
  );

  it('limpa pesquisa e página ao mudar de gabinete com a lista aberta', async () => {
    const { harness, load } = await openSecondPageOfSearch();
    enterSearch(harness, 'Pesquisa pendente');
    load.mockClear();
    const switchClinic = TestBed.inject(Auth).selectEstablishment('clinic-2');
    TestBed.inject(HttpTestingController)
      .expectOne('/api/auth/me')
      .flush({ ...userWith(['Reception']), clinicId: 'clinic-2' });
    await switchClinic;
    await new Promise((resolve) => setTimeout(resolve, 300));
    harness.detectChanges();
    expect(searchInput(harness).value).toBe('');
    expect(load).toHaveBeenLastCalledWith('', 1, 10, false);
    expect(load.mock.calls.every(([query]) => query === '')).toBe(true);
    TestBed.inject(Session).selectEstablishment(null);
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
    expect(element.textContent).not.toContain('Criar cliente');
    fixture.destroy();
  });
});
