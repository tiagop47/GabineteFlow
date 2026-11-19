import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { PagedResult, Patient } from '../../core/models';
import { Patients } from './patients';

const empty: PagedResult<Patient> = {
  items: [],
  page: 1,
  pageSize: 10,
  totalCount: 0,
  totalPages: 1,
};

function setup(patientsPage: () => Observable<PagedResult<Patient>>) {
  const load = vi.fn(patientsPage);
  TestBed.configureTestingModule({
    imports: [Patients],
    providers: [
      provideRouter([]),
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
});
