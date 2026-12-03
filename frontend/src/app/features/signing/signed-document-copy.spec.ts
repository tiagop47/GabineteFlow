import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { SignedDocumentCopy } from './signing-api';
import { SignedDocumentCopyView } from './signed-document-copy';

describe('SignedDocumentCopyView', () => {
  const sampleCopy: SignedDocumentCopy = {
    formatVersion: 1,
    signedDocumentId: 'doc-1',
    signingRequestId: 'req-1',
    kind: 'RgpdMarketingConsent',
    templateKey: 'rgpd-marketing',
    templateRevision: 1,
    rendererVersion: 1,
    title: 'Consentimento RGPD e comunicações',
    documentText: 'Autorizo o tratamento dos dados pessoais conforme descrito.',
    documentSha256: 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855',
    options: {
      promotionalSms: true,
      promotionalEmail: false,
    },
    signerName: 'Ana Ferreira',
    strokeFormatVersion: 1,
    signedAtUtc: '2026-11-25T14:30:00Z',
    strokes: [
      [
        [100, 200],
        [1200, 1800],
      ],
      [
        [1500, 900],
        [2500, 1200],
      ],
    ],
    witnessStaffMemberId: 'staff-1',
    clinicId: 'clinic-1',
    clinicName: 'Clínica Sol',
  };

  it('renders exact document text, choices, signer, SVG signature paths, hash and print classes', () => {
    TestBed.configureTestingModule({ imports: [SignedDocumentCopyView] });
    const fixture = TestBed.createComponent(SignedDocumentCopyView);
    fixture.componentRef.setInput('copy', sampleCopy);
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('h2')?.textContent?.trim()).toBe('Cópia do documento assinado');
    expect(el.querySelector('h3')?.textContent?.trim()).toBe('Consentimento RGPD e comunicações');
    expect(el.querySelector('h4')?.textContent?.trim()).toBe('Opções de consentimento escolhidas');
    expect(el.textContent).toContain('Consentimento RGPD e comunicações');
    expect(el.textContent).toContain('Autorizo o tratamento dos dados pessoais conforme descrito.');
    expect(el.textContent).toContain('Ana Ferreira');
    expect(el.textContent).toContain('Clínica Sol');
    expect(el.textContent).toContain(sampleCopy.documentSha256);
    expect(el.textContent).toContain('Sim');
    expect(el.textContent).toContain('Não');

    const paths = el.querySelectorAll('svg path');
    expect(paths.length).toBe(2);
    expect(paths[0].getAttribute('d')).toBe('M 100 200 L 1200 1800');
    expect(paths[1].getAttribute('d')).toBe('M 1500 900 L 2500 1200');

    expect(el.querySelector('[class~="print:hidden!"]')).not.toBeNull();
    expect(el.querySelector('[class~="print:block!"]')).not.toBeNull();
  });

  it('triggers window.print() when clicking «Imprimir / Guardar PDF»', () => {
    const printSpy = vi.spyOn(window, 'print').mockImplementation(() => {});
    TestBed.configureTestingModule({ imports: [SignedDocumentCopyView] });
    const fixture = TestBed.createComponent(SignedDocumentCopyView);
    fixture.componentRef.setInput('copy', sampleCopy);
    fixture.detectChanges();

    const btn = Array.from(
      fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>,
    ).find((b) => b.textContent?.includes('Imprimir / Guardar PDF'));
    expect(btn).toBeTruthy();
    btn!.click();

    expect(printSpy).toHaveBeenCalledTimes(1);
    printSpy.mockRestore();
  });
});
