import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { Patient, XdCustomer } from '../../core/models';
import { XdImport } from './xd-import';

const customer: XdCustomer = {
  id: 7,
  key: 'C-7',
  name: 'Cliente Fictício',
  taxNumber: '501234567',
  email: null,
  phone: null,
  inactive: false,
};
const patient: Patient = {
  id: 'p1',
  name: 'Cliente Fictício',
  email: null,
  phone: null,
  taxNumber: '501234567',
  active: true,
};

function create(api: Partial<ClinicApi>) {
  TestBed.configureTestingModule({
    imports: [XdImport],
    providers: [{ provide: ClinicApi, useValue: api }],
  });
  const fixture = TestBed.createComponent(XdImport);
  fixture.detectChanges();
  return fixture;
}

afterEach(() => vi.useRealTimers());

describe('XdImport pesquisa', () => {
  it('não chama a API com menos de 2 caracteres e só procura a partir daí', async () => {
    vi.useFakeTimers();
    const xdCustomers = vi.fn(() => of<XdCustomer[]>([]));
    const fixture = create({ xdCustomers, importPatient: vi.fn() });
    const component = fixture.componentInstance;

    component['query'].setValue('a');
    await vi.advanceTimersByTimeAsync(500);
    expect(xdCustomers).not.toHaveBeenCalled();

    component['query'].setValue('ab');
    await vi.advanceTimersByTimeAsync(300);
    expect(xdCustomers).toHaveBeenCalledTimes(1);
    expect(xdCustomers).toHaveBeenCalledWith('ab');
  });

  it('ignora a resposta antiga quando uma pesquisa mais recente a substitui', async () => {
    vi.useFakeTimers();
    const first = new Subject<XdCustomer[]>();
    const second = new Subject<XdCustomer[]>();
    const xdCustomers = vi
      .fn()
      .mockReturnValueOnce(first.asObservable())
      .mockReturnValueOnce(second.asObservable());
    const fixture = create({ xdCustomers, importPatient: vi.fn() });
    const component = fixture.componentInstance;

    component['query'].setValue('ana');
    await vi.advanceTimersByTimeAsync(300);
    expect(xdCustomers).toHaveBeenCalledTimes(1);

    component['query'].setValue('anabela');
    await vi.advanceTimersByTimeAsync(300);
    expect(xdCustomers).toHaveBeenCalledTimes(2);

    const newer = [{ ...customer, id: 8, name: 'Anabela Nova' }];
    second.next(newer);
    second.complete();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(component['customers']()).toEqual(newer);
    expect(fixture.nativeElement.textContent).toContain('Anabela Nova');

    first.next([{ ...customer, name: 'Resultado Antigo' }]);
    first.complete();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(component['customers']()).toEqual(newer);
    expect(fixture.nativeElement.textContent).not.toContain('Resultado Antigo');
  });

  it('ignora a resposta da pesquisa quando o contexto muda antes de chegar', async () => {
    vi.useFakeTimers();
    const pending = new Subject<XdCustomer[]>();
    const xdCustomers = vi.fn(() => pending.asObservable());
    const fixture = create({ xdCustomers, importPatient: vi.fn() });
    const component = fixture.componentInstance;

    component['query'].setValue('ana');
    await vi.advanceTimersByTimeAsync(300);
    expect(xdCustomers).toHaveBeenCalledExactlyOnceWith('ana');

    TestBed.inject(Session).bumpContextEpoch();
    fixture.detectChanges();
    pending.next([{ ...customer, name: 'Resultado de outro contexto' }]);
    pending.complete();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(component['customers']()).toEqual([]);
    expect(component['selected']()).toBeNull();
    expect(component['loading']()).toBe(false);
    expect(component['searched']()).toBe(false);
    expect(component['error']()).toBe('');
    expect(fixture.nativeElement.textContent).not.toContain('Resultado de outro contexto');
  });

  it('limpa resultados, seleção e carregamento quando o contexto muda', async () => {
    vi.useFakeTimers();
    const xdCustomers = vi.fn(() => of<XdCustomer[]>([customer]));
    const fixture = create({ xdCustomers, importPatient: vi.fn() });
    const component = fixture.componentInstance;

    component['query'].setValue('cli');
    await vi.advanceTimersByTimeAsync(300);
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(component['customers']()).toEqual([customer]);

    component['selected'].set(customer);
    component['loading'].set(true);
    component['error'].set('falha anterior');
    TestBed.inject(Session).bumpContextEpoch();
    fixture.detectChanges();

    expect(component['customers']()).toEqual([]);
    expect(component['selected']()).toBeNull();
    expect(component['loading']()).toBe(false);
    expect(component['searched']()).toBe(false);
    expect(component['error']()).toBe('');
  });

  it('mostra o erro da pesquisa e limpa o estado de carregamento', async () => {
    vi.useFakeTimers();
    const xdCustomers = vi.fn(() =>
      throwError(() => new HttpErrorResponse({ status: 503, error: { code: 'XdUnavailable' } })),
    );
    const fixture = create({ xdCustomers, importPatient: vi.fn() });
    const component = fixture.componentInstance;

    component['query'].setValue('zz');
    await vi.advanceTimersByTimeAsync(300);
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(component['error']()).toContain('XD');
    expect(component['loading']()).toBe(false);
    expect(component['customers']()).toEqual([]);
    expect(component['searched']()).toBe(true);
  });
});

describe('XdImport fecho', () => {
  it('fecha diretamente quando não há pesquisa nem seleção', () => {
    const fixture = create({ xdCustomers: vi.fn(), importPatient: vi.fn() });
    const component = fixture.componentInstance;
    const closed = vi.fn();
    component.closed.subscribe(closed);

    component['requestClose']();

    expect(closed).toHaveBeenCalledOnce();
    expect(component['confirmDiscard']()).toBe(false);
  });

  it('pede confirmação de descarte com pesquisa por guardar e só fecha ao confirmar', async () => {
    vi.useFakeTimers();
    const fixture = create({ xdCustomers: vi.fn(() => of([])), importPatient: vi.fn() });
    const component = fixture.componentInstance;
    const closed = vi.fn();
    component.closed.subscribe(closed);

    component['query'].setValue('ab');
    component['requestClose']();
    expect(component['confirmDiscard']()).toBe(true);
    expect(closed).not.toHaveBeenCalled();

    component['discardAndClose']();
    expect(component['confirmDiscard']()).toBe(false);
    expect(closed).toHaveBeenCalledOnce();
  });

  it('pede confirmação de descarte quando só há seleção', () => {
    const fixture = create({ xdCustomers: vi.fn(), importPatient: vi.fn() });
    const component = fixture.componentInstance;
    const closed = vi.fn();
    component.closed.subscribe(closed);

    component['selected'].set(customer);
    component['requestClose']();

    expect(component['confirmDiscard']()).toBe(true);
    expect(closed).not.toHaveBeenCalled();
  });
});

describe('XdImport importação', () => {
  it('emite saved com o doente devolvido pela API', async () => {
    const importPatient = vi.fn(() => of(patient));
    const fixture = create({ xdCustomers: vi.fn(), importPatient });
    const component = fixture.componentInstance;
    component['selected'].set(customer);
    const saved = vi.fn();
    component.saved.subscribe(saved);

    await component.import();

    expect(importPatient).toHaveBeenCalledWith(customer.id);
    expect(saved).toHaveBeenCalledWith(patient);
    expect(component['busy']()).toBe(false);
  });

  it('não emite saved nem erro quando a importação termina depois de destruir', async () => {
    const pending = new Subject<Patient>();
    const fixture = create({
      xdCustomers: vi.fn(),
      importPatient: () => pending.asObservable(),
    });
    const component = fixture.componentInstance;
    component['selected'].set(customer);
    const saved = vi.fn();
    component.saved.subscribe(saved);

    const promise = component.import();
    fixture.destroy();
    pending.next(patient);
    pending.complete();
    await promise;

    expect(saved).not.toHaveBeenCalled();
    expect(component['error']()).toBe('');
  });

  it('não emite saved nem erro quando o contexto muda durante a importação', async () => {
    const pending = new Subject<Patient>();
    const fixture = create({
      xdCustomers: vi.fn(),
      importPatient: () => pending.asObservable(),
    });
    const component = fixture.componentInstance;
    component['selected'].set(customer);
    const saved = vi.fn();
    component.saved.subscribe(saved);
    const session = TestBed.inject(Session);

    const promise = component.import();
    session.bumpContextEpoch();
    pending.next(patient);
    pending.complete();
    await promise;

    expect(saved).not.toHaveBeenCalled();
    expect(component['error']()).toBe('');
  });

  it('recusa importar uma seleção de um contexto anterior', async () => {
    const importPatient = vi.fn(() => of(patient));
    const fixture = create({ xdCustomers: vi.fn(), importPatient });
    const component = fixture.componentInstance;
    component['selected'].set(customer);
    const saved = vi.fn();
    component.saved.subscribe(saved);

    TestBed.inject(Session).bumpContextEpoch();
    await component.import();

    expect(importPatient).not.toHaveBeenCalled();
    expect(saved).not.toHaveBeenCalled();
    expect(component['busy']()).toBe(false);
  });
});
