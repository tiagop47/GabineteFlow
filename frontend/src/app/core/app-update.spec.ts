import { DOCUMENT } from '@angular/common';
import { DestroyRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors, HttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { AppUpdate, ReloadProtection, updateProtectionInterceptor } from './app-update';

describe('App update', () => {
  let reload: ReturnType<typeof vi.fn<() => void>>;
  let request: ReturnType<typeof vi.fn>;
  let doc: Document;
  let pathname: string;
  let target: EventTarget & {
    location: { reload: () => void };
    setInterval: typeof window.setInterval;
    clearInterval: typeof window.clearInterval;
  };

  beforeEach(() => {
    vi.useFakeTimers();
    reload = vi.fn();
    request = vi.fn().mockResolvedValue({ ok: true, json: async () => ({ revision: 'loaded' }) });
    vi.stubGlobal('fetch', request);
    target = Object.assign(new EventTarget(), {
      location: { reload },
      setInterval: window.setInterval.bind(window),
      clearInterval: window.clearInterval.bind(window),
    });
    doc = document.implementation.createHTMLDocument();
    pathname = '/caixa';
    doc.head.innerHTML = '<meta name="gf-revision" content="loaded">';
    Object.defineProperties(doc, {
      defaultView: { value: target },
      hidden: { configurable: true, value: false },
    });
    const environment = new Proxy(doc, {
      get(source, key) {
        if (key === 'location') return { pathname };
        const value = Reflect.get(source, key, source);
        return typeof value === 'function' ? value.bind(source) : value;
      },
    });
    TestBed.configureTestingModule({ providers: [{ provide: DOCUMENT, useValue: environment }] });
  });

  afterEach(() => {
    TestBed.resetTestingModule();
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('compares the loaded revision immediately, on focus and every five minutes', async () => {
    const app = TestBed.inject(AppUpdate);
    await vi.advanceTimersByTimeAsync(0);
    expect(app.available()).toBe(false);
    request.mockResolvedValue({ ok: true, json: async () => ({ revision: 'published' }) });
    target.dispatchEvent(new Event('focus'));
    await vi.advanceTimersByTimeAsync(0);
    expect(app.available()).toBe(true);
    await vi.advanceTimersByTimeAsync(300_000);
    expect(request).toHaveBeenCalledTimes(3);
    expect(request).toHaveBeenCalledWith(
      '/health/live',
      expect.objectContaining({ cache: 'no-store' }),
    );
    TestBed.resetTestingModule();
    target.dispatchEvent(new Event('focus'));
    await vi.advanceTimersByTimeAsync(300_000);
    expect(request).toHaveBeenCalledTimes(3);
  });

  it('recognizes a deploy before the first probe and a rollback to the loaded revision', async () => {
    request.mockResolvedValue({ ok: true, json: async () => ({ revision: 'new' }) });
    const app = TestBed.inject(AppUpdate);
    await vi.advanceTimersByTimeAsync(0);
    expect(app.available()).toBe(true);
    request.mockResolvedValue({ ok: true, json: async () => ({ revision: 'loaded' }) });
    await app.check();
    expect(app.available()).toBe(false);
  });

  it('keeps the confirmed notice after offline, non-success and invalid responses', async () => {
    request.mockResolvedValue({ ok: true, json: async () => ({ revision: 'new' }) });
    const app = TestBed.inject(AppUpdate);
    await vi.advanceTimersByTimeAsync(0);
    for (const result of [
      null,
      {},
      { revision: '' },
      { revision: 2 },
      { revision: 'development' },
    ]) {
      request.mockResolvedValue({ ok: true, json: async () => result });
      await app.check();
      expect(app.available()).toBe(true);
    }
    request.mockRejectedValue(new Error('offline'));
    await app.check();
    request.mockResolvedValue({ ok: false });
    await app.check();
    expect(app.available()).toBe(true);
  });

  it('avoids overlapping probes and resumes when visible', async () => {
    let resolve!: (value: unknown) => void;
    request.mockReturnValue(new Promise((done) => (resolve = done)));
    const app = TestBed.inject(AppUpdate);
    await app.check();
    expect(request).toHaveBeenCalledTimes(1);
    resolve({ ok: true, json: async () => ({ revision: 'loaded' }) });
    await vi.advanceTimersByTimeAsync(0);
    Object.defineProperty(doc, 'hidden', { value: true });
    await vi.advanceTimersByTimeAsync(300_000);
    expect(request).toHaveBeenCalledTimes(1);
    Object.defineProperty(doc, 'hidden', { value: false });
    request.mockResolvedValue({ ok: true, json: async () => ({ revision: 'new' }) });
    doc.dispatchEvent(new Event('visibilitychange'));
    await vi.advanceTimersByTimeAsync(0);
    expect(app.available()).toBe(true);
  });

  it.each(['development', ''])('does not poll an unversioned build (%s)', (revision) => {
    doc.querySelector('meta')!.content = revision;
    TestBed.inject(AppUpdate);
    expect(request).not.toHaveBeenCalled();
  });

  it('does not poll public pages', async () => {
    pathname = '/g/demo';
    const app = TestBed.inject(AppUpdate);
    await app.check();
    expect(request).not.toHaveBeenCalled();
  });

  it('asks to save a dirty form and only reloads once it is pristine', () => {
    const app = TestBed.inject(AppUpdate);
    doc.body.innerHTML = '<form class="ng-dirty"></form>';
    app.update();
    expect(app.saveFirst()).toBe(true);
    expect(reload).not.toHaveBeenCalled();
    doc.querySelector('form')!.className = 'ng-pristine';
    app.update();
    expect(reload).toHaveBeenCalledOnce();
  });

  it('protects pending writes and registered drafts, releasing destroyed owners', () => {
    const app = TestBed.inject(AppUpdate);
    const protection = TestBed.inject(ReloadProtection);
    protection.begin();
    app.update();
    expect(reload).not.toHaveBeenCalled();
    protection.end();
    let release!: () => void;
    protection.register(() => true, {
      onDestroy: (fn: () => void) => (release = fn),
    } as DestroyRef);
    app.update();
    expect(reload).not.toHaveBeenCalled();
    release();
    app.update();
    expect(reload).toHaveBeenCalledOnce();
  });
});

it('tracks mutation lifetime through completion, failure and cancellation', () => {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withInterceptors([updateProtectionInterceptor])),
      provideHttpClientTesting(),
    ],
  });
  const http = TestBed.inject(HttpClient);
  const backend = TestBed.inject(HttpTestingController);
  const protection = TestBed.inject(ReloadProtection);
  http.get('/api/read').subscribe();
  expect(protection.blocked()).toBe(false);
  backend.expectOne('/api/read').flush({});
  const first = http.post('/api/write', {}).subscribe();
  http.put('/api/second', {}).subscribe({ error: () => undefined });
  expect(protection.blocked()).toBe(true);
  backend.expectOne('/api/second').flush({}, { status: 409, statusText: 'Conflict' });
  expect(protection.blocked()).toBe(true);
  const pending = backend.expectOne('/api/write');
  first.unsubscribe();
  expect(pending.cancelled).toBe(true);
  expect(protection.blocked()).toBe(false);
  http.delete('/api/last').subscribe();
  backend.expectOne('/api/last').flush({});
  expect(protection.blocked()).toBe(false);
  backend.verify();
});
