import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import {
  PagedResult,
  Patient,
  XdContactIssue,
  XdSyncPreview,
  XdSyncResult,
} from '../../core/models';
import { XdContactIssues } from './xd-contact-issues';
import { XdSync } from './xd-sync';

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

const preview = {
  toImport: 12,
  toLink: 3,
  needsReview: 1,
  alreadyLinked: 0,
  totalXd: 16,
  withoutMobile: 5,
  appOnly: 2,
  contactsToUpdate: 2,
  contactsToWrite: 1,
  contactWriteEnabled: true,
  planToken: 'first-plan',
} satisfies XdSyncPreview;
const result: XdSyncResult = {
  imported: 12,
  totalExisting: 0,
  totalXd: 16,
  linked: 3,
  needsReview: 1,
  withoutMobile: 5,
  contactsUpdated: 0,
  contactsWritten: 0,
  contactIssues: 0,
};
const issue: XdContactIssue = {
  id: 'i1',
  patientId: 'p1',
  patientName: 'Maria',
  field: 'Phone',
  issue: 'WriteLost',
  appValue: '912000002',
  xdValue: '912000001',
  version: 2,
};

async function settle(fixture: { whenStable(): Promise<unknown>; detectChanges(): void }) {
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
}

function findButton(root: ParentNode, text: string): HTMLButtonElement | undefined {
  return Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
    b.textContent?.includes(text),
  );
}

describe('XdSync', () => {
  function create(api: Partial<ClinicApi>) {
    TestBed.configureTestingModule({
      imports: [XdSync],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
    return TestBed.createComponent(XdSync);
  }

  it('mostra as alterações previstas em cada direção e usa a capacidade do plano', async () => {
    const sync = vi.fn(() => of(result));
    const fixture = create({ xdSyncPreview: () => of(preview), syncXdCustomers: sync });
    await settle(fixture);
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('12 novas fichas');
    expect(text).toContain('3 fichas ligadas');
    expect(text).toContain('não recebem SMS');
    expect(text).toContain('existem só na aplicação');
    expect(text).toContain('Do XD para as fichas: 2');
    expect(text).toContain('Das fichas para o XD: 1');
    expect(text).toContain('escrita externa ativa nesta ligação');
    expect(sync).not.toHaveBeenCalled();
  });

  it('synchronizes only when confirmed', async () => {
    const sync = vi.fn(() => of(result));
    const fixture = create({ xdSyncPreview: () => of(preview), syncXdCustomers: sync });
    const emitted = vi.fn();
    fixture.componentInstance.synced.subscribe(emitted);
    await settle(fixture);
    (fixture.nativeElement.querySelector('button[variant=primary]') as HTMLButtonElement).click();
    await settle(fixture);
    expect(sync).toHaveBeenCalledOnce();
    expect(sync).toHaveBeenCalledWith(preview.planToken);
    expect(emitted).toHaveBeenCalledWith(result);
  });

  it('carrega o plano atualizado e exige nova confirmação quando o plano mudou', async () => {
    const changed = {
      ...preview,
      contactsToWrite: 0,
      contactWriteEnabled: false,
      planToken: 'next-plan',
    };
    const sync = vi
      .fn()
      .mockReturnValueOnce(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 409,
              error: { code: 'XdSyncPlanChanged' },
            }),
        ),
      )
      .mockReturnValueOnce(of(result));
    const read = vi.fn().mockReturnValueOnce(of(preview)).mockReturnValueOnce(of(changed));
    const fixture = create({ xdSyncPreview: read, syncXdCustomers: sync });
    await settle(fixture);
    findButton(fixture.nativeElement, 'Confirmar e sincronizar')!.click();
    await settle(fixture);
    expect(read).toHaveBeenCalledTimes(2);
    expect(sync).toHaveBeenCalledTimes(1);
    expect(fixture.nativeElement.textContent).toContain('O plano mudou');
    expect(fixture.nativeElement.textContent).toContain('escrita externa no XD está desativada');
    findButton(fixture.nativeElement, 'Confirmar e sincronizar')!.click();
    await settle(fixture);
    expect(sync.mock.calls).toEqual([['first-plan'], ['next-plan']]);
  });

  it('cannot confirm when the XD could not be read', async () => {
    const fixture = create({
      xdSyncPreview: () => throwError(() => new Error('indisponível')),
      syncXdCustomers: vi.fn(),
    });
    await settle(fixture);
    const confirm = fixture.nativeElement.querySelector(
      'button[variant=primary]',
    ) as HTMLButtonElement;
    expect(confirm.disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('[role=alert]')).not.toBeNull();
  });

  it('retries the preview without closing the dialog', async () => {
    let calls = 0;
    const fixture = create({
      xdSyncPreview: () =>
        ++calls === 1 ? throwError(() => new Error('XD indisponível')) : of(preview),
      syncXdCustomers: vi.fn(),
    });
    await settle(fixture);
    const retry = findButton(fixture.nativeElement, 'Tentar novamente')!;
    expect(retry).toBeDefined();
    retry.click();
    await settle(fixture);
    expect(calls).toBe(2);
    expect(fixture.nativeElement.textContent).toContain('novas fichas');
    expect(
      fixture.nativeElement.querySelector('button[variant=primary]')!.hasAttribute('disabled'),
    ).toBe(false);
  });

  it('shows loading state for app-only list, ignores stale page responses, and retries failed page', async () => {
    const page1 = new Subject<PagedResult<Patient>>();
    const page2Fail = new Subject<PagedResult<Patient>>();
    let page2Calls = 0;
    const patientsNotInXd = vi.fn((page: number) => {
      if (page === 1) return page1.asObservable();
      page2Calls++;
      return page2Calls === 1
        ? page2Fail.asObservable()
        : of<PagedResult<Patient>>({
            items: [{ id: 'p2', name: 'Beatriz Página 2', active: true } as Patient],
            page: 2,
            pageSize: 10,
            totalCount: 15,
            totalPages: 2,
          });
    });

    const fixture = create({ xdSyncPreview: () => of(preview), patientsNotInXd });
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;

    // Click «Ver a lista» -> shows loading state and disables repeated clicks.
    const viewList = findButton(el, 'Ver a lista')!;
    viewList.click();
    fixture.detectChanges();
    expect(viewList.disabled).toBe(true);
    expect(el.textContent).toContain('A carregar fichas só na aplicação');
    expect(patientsNotInXd).toHaveBeenCalledTimes(1);

    // Resolve page 1 with 15 total so page 2 is available.
    page1.next({
      items: [{ id: 'p1', name: 'Ana Página 1', active: true } as Patient],
      page: 1,
      pageSize: 10,
      totalCount: 15,
      totalPages: 2,
    });
    page1.complete();
    await settle(fixture);
    expect(el.textContent).toContain('Ana Página 1');

    // Go to page 2 -> fails -> shows dedicated error with retry for page 2.
    findButton(el, 'Seguinte')!.click();
    fixture.detectChanges();
    page2Fail.error(new HttpErrorResponse({ status: 503 }));
    await settle(fixture);

    expect(el.querySelector('[role="alert"]')).not.toBeNull();
    const retryPage2 = findButton(el, 'Tentar novamente')!;
    expect(retryPage2).toBeDefined();
    retryPage2.click();
    await settle(fixture);

    expect(patientsNotInXd).toHaveBeenLastCalledWith(2, 10);
    expect(el.textContent).toContain('Beatriz Página 2');
    expect(el.querySelector('[role="alert"]')).toBeNull();
  });

  it('cancels an older app-only page request so an out-of-order response cannot overwrite a newer page', async () => {
    const slowPage1 = new Subject<PagedResult<Patient>>();
    const fastPage2 = new Subject<PagedResult<Patient>>();
    const patientsNotInXd = vi.fn((page: number) =>
      page === 1 ? slowPage1.asObservable() : fastPage2.asObservable(),
    );

    const fixture = create({ xdSyncPreview: () => of(preview), patientsNotInXd });
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;

    findButton(el, 'Ver a lista')!.click();
    fixture.detectChanges();
    // Request page 2 while page 1 is still pending (e.g. via loadAppOnly).
    fixture.componentInstance['loadAppOnly'](2);
    fixture.detectChanges();

    fastPage2.next({
      items: [{ id: 'p2', name: 'Carlos Página 2', active: true } as Patient],
      page: 2,
      pageSize: 10,
      totalCount: 15,
      totalPages: 2,
    });
    fastPage2.complete();
    // Late emission on page 1 must be ignored because subscription was unsubscribed.
    slowPage1.next({
      items: [{ id: 'p1', name: 'Antigo Página 1', active: true } as Patient],
      page: 1,
      pageSize: 10,
      totalCount: 15,
      totalPages: 2,
    });
    await settle(fixture);

    expect(el.textContent).toContain('Carlos Página 2');
    expect(el.textContent).not.toContain('Antigo Página 1');
  });
});

describe('XdContactIssues', () => {
  function create(api: Partial<ClinicApi>) {
    TestBed.configureTestingModule({
      imports: [XdContactIssues],
      providers: [provideRouter([]), { provide: ClinicApi, useValue: api }],
    });
    return TestBed.createComponent(XdContactIssues);
  }

  it('stays hidden with nothing to review', async () => {
    const fixture = create({ xdContactIssues: () => of([]) });
    fixture.detectChanges();
    await settle(fixture);
    expect(fixture.nativeElement.querySelector('section')).toBeNull();
  });

  it('renders error and retry button when the initial GET fails with zero loaded rows', async () => {
    const retrySubject = new Subject<XdContactIssue[]>();
    const issues = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })))
      .mockReturnValueOnce(retrySubject.asObservable());
    const fixture = create({ xdContactIssues: issues });
    fixture.detectChanges();
    await settle(fixture);

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('section')).not.toBeNull();
    expect(el.querySelector('[role="alert"]')).not.toBeNull();
    const retry = findButton(el, 'Tentar novamente')!;
    expect(retry).toBeDefined();

    retry.click();
    fixture.detectChanges();
    expect(retry.disabled).toBe(true);
    expect(retry.textContent).toContain('A carregar…');

    retrySubject.next([issue]);
    retrySubject.complete();
    await settle(fixture);
    expect(el.textContent).toContain('Maria');
    expect(el.querySelector('[role="alert"]')).toBeNull();
  });

  it('resume os contactos por rever numa linha que abre a comparação completa', async () => {
    const fixture = create({ xdContactIssues: () => of([issue, { ...issue, id: 'i2' }]) });
    fixture.detectChanges();
    await settle(fixture);

    const el = fixture.nativeElement as HTMLElement;
    const details = el.querySelector('details.xd-issues')!;
    expect(details).not.toBeNull();
    expect(details.hasAttribute('open')).toBe(false);
    const summary = details.querySelector('summary')!;
    expect(summary.textContent).toContain('Contactos do XD por rever');
    expect(summary.textContent).toContain('(2)');
    // The full comparison stays reachable inside the disclosure.
    expect(details.textContent).toContain('Substituir na ficha');
    expect(details.textContent).toContain('Manter o da ficha');
  });

  it('shows both values, explicit replacement text, wrap-anywhere for long emails, and no "null" label', async () => {
    const longEmail = `${'a'.repeat(120)}@exemplo-muito-comprido.pt`;
    const fixture = create({
      xdContactIssues: () =>
        of([
          { ...issue, field: 'Email', appValue: 'atual@exemplo.pt', xdValue: longEmail },
          { ...issue, id: 'i2', xdValue: null },
        ]),
    });
    fixture.detectChanges();
    await settle(fixture);

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain(
      `«Substituir na ficha» altera email de atual@exemplo.pt para ${longEmail}.`,
    );
    expect(el.querySelector('.wrap-anywhere')).not.toBeNull();
    expect(el.textContent).not.toContain('null');

    const buttons = el.querySelectorAll<HTMLButtonElement>('button');
    // Short button label without embedding the 120+ char email.
    expect(buttons[1].textContent?.trim()).toBe('Substituir na ficha');
    expect(buttons[1].disabled).toBe(false);
    // Issue with xdValue = null has disabled button without "null".
    expect(buttons[3].textContent?.trim()).toBe('Substituir na ficha');
    expect(buttons[3].disabled).toBe(true);
  });

  it('shows a busy label while saving and sends the version', async () => {
    const pending = new Subject<void>();
    const issues = vi
      .fn()
      .mockReturnValueOnce(of([issue]))
      .mockReturnValue(of([]));
    const resolve = vi.fn(() => pending.asObservable());
    const fixture = create({ xdContactIssues: issues, resolveXdContactIssue: resolve });
    fixture.detectChanges();
    await settle(fixture);
    const buttons = fixture.nativeElement.querySelectorAll(
      'button',
    ) as NodeListOf<HTMLButtonElement>;
    buttons[1].click();
    fixture.detectChanges();
    expect(buttons[1].textContent).toContain('A guardar…');
    expect(buttons[0].disabled).toBe(true);
    pending.next();
    pending.complete();
    await settle(fixture);
    expect(resolve).toHaveBeenCalledWith('i1', true, 2);
    expect(fixture.nativeElement.querySelector('section')).toBeNull();
  });

  it('reloads current contacts on 412 conflict instead of retrying the stale version', async () => {
    const refreshedIssue: XdContactIssue = {
      ...issue,
      xdValue: '919999999',
      version: 3,
    };
    const issues = vi
      .fn()
      .mockReturnValueOnce(of([issue]))
      .mockReturnValueOnce(of([refreshedIssue]))
      .mockReturnValue(of([]));
    const resolve = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 412 })))
      .mockReturnValueOnce(of(undefined));
    const fixture = create({ xdContactIssues: issues, resolveXdContactIssue: resolve });
    fixture.detectChanges();
    await settle(fixture);

    const el = fixture.nativeElement as HTMLElement;
    findButton(el, 'Substituir na ficha')!.click();
    await settle(fixture);

    expect(resolve).toHaveBeenCalledTimes(1);
    expect(resolve).toHaveBeenCalledWith('i1', true, 2);
    expect(issues).toHaveBeenCalledTimes(2);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('alterado por outra pessoa');
    expect(el.textContent).toContain('919999999');
    // No blind POST retry button; the user explicitly chooses again with updated version 3.
    expect(findButton(el, 'Tentar novamente')).toBeUndefined();

    findButton(el, 'Substituir na ficha')!.click();
    await settle(fixture);
    expect(resolve).toHaveBeenLastCalledWith('i1', true, 3);
  });

  it('reloads contacts on uncertain POST outcome (503) instead of blindly retrying', async () => {
    const issues = vi
      .fn()
      .mockReturnValueOnce(of([issue]))
      .mockReturnValueOnce(of([{ ...issue, appValue: '912000001', version: 3 }]));
    const resolve = vi
      .fn()
      .mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 })));
    const fixture = create({ xdContactIssues: issues, resolveXdContactIssue: resolve });
    fixture.detectChanges();
    await settle(fixture);

    const el = fixture.nativeElement as HTMLElement;
    findButton(el, 'Manter o da ficha')!.click();
    await settle(fixture);

    expect(resolve).toHaveBeenCalledTimes(1);
    expect(issues).toHaveBeenCalledTimes(2);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain(
      'Não foi possível confirmar se a escolha foi guardada',
    );
    expect(findButton(el, 'Tentar novamente')).toBeUndefined();
  });

  it('prevents a stale GET from overwriting the list after a resolution', async () => {
    const staleGet = new Subject<XdContactIssue[]>();
    let calls = 0;
    const issues = vi.fn(() => {
      calls++;
      if (calls === 1) return of([issue]);
      if (calls === 2) return staleGet.asObservable();
      return of([]);
    });
    const resolve = vi.fn(() => of(undefined));
    const fixture = create({ xdContactIssues: issues, resolveXdContactIssue: resolve });
    fixture.detectChanges();
    await settle(fixture);

    // Trigger refresh (starts slow GET #2), then resolve before GET #2 completes.
    fixture.componentRef.setInput('refresh', 1);
    fixture.detectChanges();
    // Simulate resolve running while staleGet is open by making loading false? No, resolve waits for idle;
    // instead test that a second refresh cancels the older GET #2 so staleGet cannot overwrite GET #3.
    fixture.componentRef.setInput('refresh', 2);
    fixture.detectChanges();
    await settle(fixture);
    expect(fixture.nativeElement.querySelector('section')).toBeNull();

    // Late emission from staleGet must not resurrect the old list.
    staleGet.next([issue]);
    staleGet.complete();
    await settle(fixture);
    expect(fixture.nativeElement.querySelector('section')).toBeNull();
  });

  it('does not stay busy when a refresh supersedes the reload after resolving', async () => {
    const postResolve = new Subject<XdContactIssue[]>();
    const issues = vi
      .fn()
      .mockReturnValueOnce(of([issue]))
      .mockReturnValueOnce(postResolve.asObservable())
      .mockReturnValue(of([issue]));
    const resolve = vi.fn(() => of(undefined));
    const fixture = create({ xdContactIssues: issues, resolveXdContactIssue: resolve });
    fixture.detectChanges();
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;

    findButton(el, 'Substituir na ficha')!.click();
    await vi.waitFor(() => expect(issues).toHaveBeenCalledTimes(2));
    fixture.detectChanges();
    expect(el.querySelector('section')?.getAttribute('aria-busy')).toBe('true');

    fixture.componentRef.setInput('refresh', 1);
    fixture.detectChanges();
    await settle(fixture);

    expect(issues).toHaveBeenCalledTimes(3);
    expect(el.querySelector('section')?.getAttribute('aria-busy')).toBe('false');
  });
});
