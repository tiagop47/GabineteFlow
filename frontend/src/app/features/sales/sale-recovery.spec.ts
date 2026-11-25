import { TestBed } from '@angular/core/testing';
import { PAYMENT_METHOD_OPTIONS } from '../../core/models';
import { SaleAttempt, SaleRecoveryStore } from './sale-recovery';

const attempt = (): SaleAttempt => ({
  key: 'sale-key',
  body: { method: 'Cash', patientId: 'patient', items: [{ articleId: 'article', quantity: 2 }] },
});
const storageKey = 'gabineteflow.sale-recovery.v1:user:clinic';

describe('SaleRecoveryStore', () => {
  let store: SaleRecoveryStore;

  beforeEach(() => {
    sessionStorage.clear();
    store = TestBed.inject(SaleRecoveryStore);
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    sessionStorage.clear();
  });

  it('returns null only when the context has no saved attempt', () => {
    expect(store.read('user', 'clinic')).toBeNull();
  });

  it('survives a new store instance and isolates users and clinics', () => {
    store.save('user', 'clinic', attempt());
    expect(new SaleRecoveryStore().read('user', 'clinic')).toEqual(attempt());
    expect(store.read('other', 'clinic')).toBeNull();
    expect(store.read('user', 'other')).toBeNull();
  });

  it('encodes context separators without collisions', () => {
    store.save('user:a', 'clinic', attempt());
    store.save('user', 'a:clinic', { ...attempt(), key: 'other-key' });
    expect(store.read('user:a', 'clinic')?.key).toBe('sale-key');
    expect(store.read('user', 'a:clinic')?.key).toBe('other-key');
    expect(sessionStorage.getItem('gabineteflow.sale-recovery.v1:user%3Aa:clinic')).not.toBeNull();
  });

  it.each(PAYMENT_METHOD_OPTIONS)('accepts payment method $value', ({ value }) => {
    const saved = attempt();
    saved.body.method = value;
    saved.body.patientId = null;
    store.save('user', 'clinic', saved);
    expect(store.read('user', 'clinic')).toEqual(saved);
  });

  it('persists only allowlisted fields, including nested runtime extras', () => {
    const dirty = {
      ...attempt(),
      notes: 'private',
      body: {
        ...attempt().body,
        patientName: 'Synthetic name',
        email: 'synthetic@example.test',
        clinicalNotes: 'private',
        items: [{ articleId: 'article', quantity: 2, name: 'Name', price: 10 }],
      },
    };
    store.save('user', 'clinic', dirty);
    expect(JSON.parse(sessionStorage.getItem(storageKey)!)).toEqual(attempt());
    sessionStorage.setItem(storageKey, JSON.stringify(dirty));
    expect(store.read('user', 'clinic')).toEqual(attempt());
  });

  it('detaches both the saved input and every returned snapshot', () => {
    const original = attempt();
    store.save('user', 'clinic', original);
    original.key = 'changed';
    original.body.items[0].quantity = 999;
    const recovered = store.read('user', 'clinic')!;
    recovered.body.patientId = null;
    recovered.body.items[0].articleId = 'changed';
    recovered.body.items.push({ articleId: 'extra', quantity: 1 });
    expect(store.read('user', 'clinic')).toEqual(attempt());
  });

  const invalid: unknown[] = [
    null,
    [],
    {},
    { ...attempt(), key: '' },
    { ...attempt(), key: '   ' },
    { ...attempt(), key: 'a'.repeat(65) },
    { ...attempt(), body: null },
    ...['cash', 'toString', '', null].map((method) => ({
      ...attempt(),
      body: { ...attempt().body, method },
    })),
    ...['', ' ', 1, undefined].map((patientId) => ({
      ...attempt(),
      body: { ...attempt().body, patientId },
    })),
    ...[
      null,
      [],
      Array.from({ length: 101 }, () => ({ articleId: 'a', quantity: 1 })),
      [null],
      [{ articleId: '', quantity: 1 }],
      [{ articleId: ' ', quantity: 1 }],
      ...[0, 1000, 1.5, '1', null].map((quantity) => [{ articleId: 'a', quantity }]),
    ].map((items) => ({ ...attempt(), body: { ...attempt().body, items } })),
  ];

  it.each(invalid)('fails closed for invalid schema %# without deleting it', (value) => {
    const raw = JSON.stringify(value);
    sessionStorage.setItem(storageKey, raw);
    expect(() => store.read('user', 'clinic')).toThrow();
    expect(() => store.clear('user', 'clinic', 'sale-key')).toThrow();
    expect(sessionStorage.getItem(storageKey)).toBe(raw);
    expect(() => store.save('user', 'clinic', value as SaleAttempt)).toThrow();
    expect(sessionStorage.getItem(storageKey)).toBe(raw);
  });

  it('rejects malformed JSON without removing it', () => {
    sessionStorage.setItem(storageKey, '{broken');
    expect(() => store.read('user', 'clinic')).toThrow();
    expect(() => store.clear('user', 'clinic', 'sale-key')).toThrow();
    expect(sessionStorage.getItem(storageKey)).toBe('{broken');
  });

  it.each([
    ['', 'clinic'],
    ['user', ''],
    [' ', 'clinic'],
    ['user', ' '],
  ])('rejects an empty context (%s, %s)', (user, clinic) => {
    expect(() => store.read(user, clinic)).toThrow();
    expect(() => store.save(user, clinic, attempt())).toThrow();
    expect(() => store.clear(user, clinic, 'sale-key')).toThrow();
    expect(sessionStorage.length).toBe(0);
  });

  it('propagates read and write failures without removing the previous attempt', () => {
    store.save('user', 'clinic', attempt());
    const read = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('read blocked');
    });
    expect(() => store.read('user', 'clinic')).toThrow('read blocked');
    expect(() => store.clear('user', 'clinic', 'sale-key')).toThrow('read blocked');
    read.mockRestore();
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('quota');
    });
    expect(() => store.save('user', 'clinic', attempt())).toThrow('quota');
    expect(store.read('user', 'clinic')).toEqual(attempt());
  });

  it('reverts the recovery reference when the body cannot be saved', () => {
    store.save('user', 'clinic', attempt());
    const setItem = Storage.prototype.setItem;
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(function (
      this: Storage,
      key: string,
      value: string,
    ) {
      if (key === storageKey) throw new Error('quota');
      setItem.call(this, key, value);
    });

    expect(() => store.save('user', 'clinic', { ...attempt(), key: 'new-key' })).toThrow('quota');
    expect(store.read('user', 'clinic')).toEqual(attempt());
    expect(store.readKey('user', 'clinic')).toBe('sale-key');
  });

  it('throws when session storage itself is unavailable', () => {
    vi.stubGlobal('sessionStorage', undefined);
    expect(() => store.read('user', 'clinic')).toThrow();
    expect(() => store.save('user', 'clinic', attempt())).toThrow();
    expect(() => store.clear('user', 'clinic', 'sale-key')).toThrow();
  });

  it('clears only the matching current attempt in its context', () => {
    store.save('user', 'clinic', attempt());
    store.save('other', 'clinic', attempt());
    store.save('user', 'other', attempt());
    store.save('user', 'clinic', { ...attempt(), key: 'new-key' });
    store.clear('user', 'clinic', 'sale-key');
    expect(store.read('user', 'clinic')?.key).toBe('new-key');
    store.clear('user', 'clinic', 'new-key');
    expect(store.read('user', 'clinic')).toBeNull();
    expect(store.read('other', 'clinic')).toEqual(attempt());
    expect(store.read('user', 'other')).toEqual(attempt());
  });

  it('propagates removal failures and preserves the attempt', () => {
    store.save('user', 'clinic', attempt());
    vi.spyOn(Storage.prototype, 'removeItem').mockImplementation(() => {
      throw new Error('remove blocked');
    });
    expect(() => store.clear('user', 'clinic', 'sale-key')).toThrow('remove blocked');
    expect(store.read('user', 'clinic')).toEqual(attempt());
  });
});
