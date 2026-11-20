import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { PatientPrivacy } from './patient-privacy';

describe('Direitos RGPD do paciente', () => {
  it('anonimizar exige confirmação e envia o nome escrito e a versão carregada', async () => {
    TestBed.configureTestingModule({
      imports: [PatientPrivacy],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(PatientPrivacy);
    fixture.componentRef.setInput('patient', {
      id: 'p1',
      name: 'Ana',
      email: null,
      phone: null,
      taxNumber: null,
      active: true,
      version: 4,
    });
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).not.toContain('Confirmar anonimização');
    Array.from(page.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Anonimizar'))!
      .click();
    fixture.detectChanges();
    const anonymized = vi.fn();
    fixture.componentInstance.anonymized.subscribe(anonymized);
    const done = fixture.componentInstance['anonymize']('Ana');
    const request = TestBed.inject(HttpTestingController).expectOne('/api/patients/p1/anonymize');
    expect(request.request.body).toEqual({ confirmName: 'Ana', version: 4 });
    request.flush(null);
    await done;
    expect(anonymized).toHaveBeenCalledWith('p1');
  });
});
