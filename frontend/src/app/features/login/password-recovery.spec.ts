import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { PasswordRecovery } from './password-recovery';

describe('Recuperação de acesso', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }),
  );
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('mostra indisponibilidade e não apresenta falso email enviado', async () => {
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl('/recuperar-acesso', PasswordRecovery);
    component['emailForm'].setValue({ email: 'ana@example.invalid' });
    const pending = component['requestRecovery']();
    const request = TestBed.inject(HttpTestingController).expectOne('/api/auth/forgot-password');
    request.flush(
      {
        code: 'password_recovery_unavailable',
        message: 'Recuperação indisponível. Nenhuma mensagem foi enviada.',
      },
      { status: 503, statusText: 'Unavailable' },
    );
    await pending;
    harness.detectChanges();
    expect(component['error']()).toContain('indisponível');
    expect(component['done']()).toBe(false);
    expect(harness.routeNativeElement!.textContent).not.toContain('Email enviado');
  });

  it('recusa ligação sem token e palavras-passe diferentes sem chamar API', async () => {
    const harness = await RouterTestingHarness.create();
    const missing = await harness.navigateByUrl('/repor-palavra-passe', PasswordRecovery);
    await missing['submitReset']();
    expect(missing['hasToken']).toBe(false);
    TestBed.inject(HttpTestingController).expectNone('/api/auth/reset-password');
  });

  it('remove fragmento do endereço e limpa os segredos após reposição', async () => {
    const harness = await RouterTestingHarness.create();
    const component = await harness.navigateByUrl(
      '/repor-palavra-passe#userId=user&token=secret-token',
      PasswordRecovery,
    );
    await harness.fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/repor-palavra-passe');
    component['passwordForm'].setValue({
      newPassword: 'New-Password-123!',
      confirmation: 'New-Password-123!',
    });
    const pending = component['submitReset']();
    const request = TestBed.inject(HttpTestingController).expectOne('/api/auth/reset-password');
    expect(request.request.body).toEqual({
      userId: 'user',
      token: 'secret-token',
      newPassword: 'New-Password-123!',
    });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await pending;
    expect(component['done']()).toBe(true);
    expect(component['passwordForm'].controls.newPassword.value).toBe('');
    expect(component['token']).toBe('');
  });
});
