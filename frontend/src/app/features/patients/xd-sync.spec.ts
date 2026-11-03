import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { XdContactIssue, XdSyncPreview, XdSyncResult } from '../../core/models';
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

const preview: XdSyncPreview = {
  toImport: 12,
  toLink: 3,
  needsReview: 1,
  alreadyLinked: 0,
  totalXd: 16,
  withoutMobile: 5,
  appOnly: 2,
};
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
};

async function settle(fixture: { whenStable(): Promise<unknown>; detectChanges(): void }) {
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
}

describe('XdSync', () => {
  function create(api: Partial<ClinicApi>) {
    TestBed.configureTestingModule({
      imports: [XdSync],
      providers: [{ provide: ClinicApi, useValue: api }],
    });
    return TestBed.createComponent(XdSync);
  }

  it('shows what would happen and writes nothing before confirming', async () => {
    const sync = vi.fn(() => of(result));
    const fixture = create({ xdSyncPreview: () => of(preview), syncXdCustomers: sync });
    await settle(fixture);
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('12 novas fichas');
    expect(text).toContain('3 fichas ligadas');
    expect(text).toContain('não recebem SMS');
    expect(text).toContain('existem só na aplicação');
    expect(sync).not.toHaveBeenCalled();
  });

  it('synchronizes only when confirmed', async () => {
    const sync = vi.fn(() => of(result));
    const fixture = create({ xdSyncPreview: () => of(preview), syncXdCustomers: sync });
    const emitted = vi.fn();
    fixture.componentInstance.synced.subscribe(emitted);
    await settle(fixture);
    (fixture.nativeElement.querySelector('button.primary') as HTMLButtonElement).click();
    await settle(fixture);
    expect(sync).toHaveBeenCalledOnce();
    expect(emitted).toHaveBeenCalledWith(result);
  });

  it('cannot confirm when the XD could not be read', async () => {
    const fixture = create({
      xdSyncPreview: () => throwError(() => new Error('indisponível')),
      syncXdCustomers: vi.fn(),
    });
    await settle(fixture);
    const confirm = fixture.nativeElement.querySelector('button.primary') as HTMLButtonElement;
    expect(confirm.disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('[role=alert]')).not.toBeNull();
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

  it('shows both values and sends the choice', async () => {
    const issues = vi
      .fn()
      .mockReturnValueOnce(of([issue]))
      .mockReturnValue(of([]));
    const resolve = vi.fn(() => of(undefined));
    const fixture = create({ xdContactIssues: issues, resolveXdContactIssue: resolve });
    fixture.detectChanges();
    await settle(fixture);
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('912000002');
    expect(text).toContain('912000001');
    expect(text).toContain('desfeita no XD');
    const buttons = fixture.nativeElement.querySelectorAll(
      'button',
    ) as NodeListOf<HTMLButtonElement>;
    buttons[0].click();
    await settle(fixture);
    expect(resolve).toHaveBeenCalledWith('i1', false);
    expect(fixture.nativeElement.querySelector('section')).toBeNull();
  });

  it('does not offer the XD value when the XD has none', async () => {
    const fixture = create({ xdContactIssues: () => of([{ ...issue, xdValue: null }]) });
    fixture.detectChanges();
    await settle(fixture);
    const buttons = fixture.nativeElement.querySelectorAll(
      'button',
    ) as NodeListOf<HTMLButtonElement>;
    expect(buttons[1].disabled).toBe(true);
  });
});
