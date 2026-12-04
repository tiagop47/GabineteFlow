import { expect, test } from '@playwright/test';
import { installMockApi } from './mock-api';

// Synthetic data only. Printing must never carry the client record behind the dialog.
const documentText = [
  'Declaro que fui informada sobre o tratamento dos meus dados pessoais, nos termos do RGPD.',
  '',
  '1. Finalidades: gestão de marcações e acompanhamento.',
  '2. Direitos: acesso, retificação, apagamento e oposição.',
].join('\n');

const signingRequest = {
  id: 'req-1',
  patientId: 'pat-1',
  kind: 'RgpdMarketingConsent',
  status: 'Signed',
  statusReason: null,
  templateRevision: 1,
  title: 'Consentimento RGPD e marketing',
  createdAtUtc: '2026-12-01T10:00:00Z',
  expiresAtUtc: '2026-12-01T11:00:00Z',
  witnessStaffMemberId: 'st-1',
  signedDocumentId: 'doc-1',
  closedAtUtc: '2026-12-01T10:05:00Z',
};

const signedCopy = {
  formatVersion: 1,
  signedDocumentId: 'doc-1',
  signingRequestId: 'req-1',
  kind: 'RgpdMarketingConsent',
  templateKey: 'rgpd-marketing',
  templateRevision: 1,
  rendererVersion: 1,
  title: 'Consentimento RGPD e marketing',
  clinicName: 'Clínica Tejo · Lisboa',
  documentText,
  documentSha256: 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855',
  options: { promotionalSms: true, promotionalEmail: false },
  signerName: 'Beatriz Almeida Costa',
  strokeFormatVersion: 1,
  strokes: [
    [
      [400, 3000],
      [900, 1200],
      [1500, 3200],
      [2100, 1000],
      [2700, 3100],
    ],
  ],
  signedAtUtc: '2026-12-01T10:05:00Z',
  witnessStaffMemberId: 'st-1',
};

test('a cópia assinada imprime só a folha do documento', async ({ page }) => {
  // The browser print dialog cannot be driven; print media emulation checks the output instead.
  await page.addInitScript(() => {
    window.print = () => {};
  });
  await installMockApi(page);
  await page.route('**/api/documents/signing-requests?**', (route) =>
    route.fulfill({ json: [signingRequest] }),
  );
  await page.route('**/api/documents/doc-1/copy', (route) => route.fulfill({ json: signedCopy }));

  await page.goto('/pacientes/pat-1');
  const record = page.getByText('Reavaliação da mobilidade articular do ombro direito');
  await expect(record).toBeVisible();
  await page.getByRole('button', { name: 'Ver cópia / PDF' }).click();
  await expect(page.getByText('Assinatura recolhida')).toBeVisible();

  // Browser print (Ctrl+P) with the copy open: the record must already be off the paper.
  await page.emulateMedia({ media: 'print' });
  await expect(record).toBeHidden();
  await page.emulateMedia({ media: 'screen' });

  await page.getByRole('button', { name: 'Imprimir / Guardar PDF' }).click();
  await page.emulateMedia({ media: 'print' });
  await expect(record).toBeHidden();
  await expect(page.getByRole('dialog')).toBeHidden();
  const sheet = page.locator('.gf-print-root .signed-copy-sheet');
  await expect(sheet).toBeVisible();
  await expect(sheet).toContainText('Beatriz Almeida Costa');
  await expect(sheet.locator('svg path')).toHaveCount(1);
  await expect(sheet.locator('button')).toHaveCount(0);
});
