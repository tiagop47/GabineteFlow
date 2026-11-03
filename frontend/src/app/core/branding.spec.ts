import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { runInInjectionContext, EnvironmentInjector } from '@angular/core';
import { Branding, loadBranding } from './branding';

describe('Branding', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }),
  );

  const load = () => runInInjectionContext(TestBed.inject(EnvironmentInjector), loadBranding);

  it('shows the product name until a clinic name is set', () => {
    const branding = TestBed.inject(Branding);
    expect(branding.name()).toBe('GabineteFlow');
    expect(branding.custom()).toBe(false);
    branding.set('  Clínica da Foz ');
    expect(branding.name()).toBe('Clínica da Foz');
    expect(branding.custom()).toBe(true);
    branding.set('   ');
    expect(branding.name()).toBe('GabineteFlow');
  });

  it('applies the configured name to the page already open', async () => {
    TestBed.inject(Title).setTitle('Agenda · GabineteFlow');
    load();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/public/branding')
      .flush({ name: 'Clínica da Foz' });
    await new Promise((resolve) => setTimeout(resolve));
    expect(TestBed.inject(Title).getTitle()).toBe('Agenda · Clínica da Foz');
  });

  it('keeps the product name when the name cannot be read', async () => {
    load();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/public/branding')
      .flush(null, { status: 500, statusText: 'Erro' });
    await new Promise((resolve) => setTimeout(resolve));
    expect(TestBed.inject(Branding).name()).toBe('GabineteFlow');
  });
});
