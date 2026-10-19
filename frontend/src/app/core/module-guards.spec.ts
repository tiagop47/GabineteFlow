import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { licensed, Session } from './auth';

describe('Licenciamento no frontend', () => {
  beforeEach(() => TestBed.configureTestingModule({ providers: [provideRouter([])] }));
  it('não concede módulos quando o contrato da sessão os omite', () => {
    const session = TestBed.inject(Session);
    expect(session.hasModule('Reports')).toBe(false);
    session.user.set({
      id: 'user',
      name: 'Ana',
      clinicId: 'clinic',
      clinicName: 'Gabinete',
      roles: ['Admin'],
      timeZone: 'Europe/Lisbon',
    });
    expect(session.hasModule('Reports')).toBe(false);
  });
  it('leva à página de módulos quando a organização não tem a licença', () => {
    const result = TestBed.runInInjectionContext(() =>
      licensed('SmartScheduling')({} as never, {} as never),
    );
    expect(result).toBeInstanceOf(UrlTree);
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe(
      '/modulos?module=SmartScheduling',
    );
  });
});
