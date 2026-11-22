import { describe, expect, it } from 'vitest';
import { decodeBookingResume, encodeBookingResume } from './booking-resume';

describe('booking-resume', () => {
  it('codifica e descodifica payload limitado sem PII', () => {
    const encoded = encodeBookingResume({
      serviceId: 'svc-1',
      practitionerId: 'prac-1',
      visitDate: '2099-05-10',
      selectedStartInstant: '2099-05-10T10:00:00Z',
    });
    expect(encoded).toBeTruthy();
    expect(encoded!.length).toBeLessThanOrEqual(320);
    expect(decodeBookingResume(encoded!)).toEqual({
      serviceId: 'svc-1',
      practitionerId: 'prac-1',
      visitDate: '2099-05-10',
      selectedStartInstant: '2099-05-10T10:00:00Z',
    });
    const decodedJson = atob(encoded!.replace(/-/g, '+').replace(/_/g, '/'));
    expect(decodedJson).not.toContain('name');
    expect(decodedJson).not.toContain('email');
    expect(decodedJson).not.toContain('phone');
    expect(decodedJson).not.toContain('token');
  });

  it('aceita practitionerId nulo e rejeita payloads inválidos ou fora dos limites', () => {
    const encoded = encodeBookingResume({
      serviceId: 'svc-1',
      practitionerId: null,
      visitDate: '2099-05-10',
      selectedStartInstant: '2099-05-10T10:00:00Z',
    });
    expect(decodeBookingResume(encoded!)).toMatchObject({ practitionerId: null });
    expect(decodeBookingResume(null)).toBeNull();
    expect(decodeBookingResume('')).toBeNull();
    expect(decodeBookingResume('not-base64')).toBeNull();
    expect(decodeBookingResume('a'.repeat(321))).toBeNull();
    const withExtra = btoa(
      JSON.stringify({ s: 'svc', p: null, d: '2099-05-10', t: '2099-05-10T10:00:00Z', x: '1' }),
    )
      .replace(/\+/g, '-')
      .replace(/\//g, '_')
      .replace(/=+$/g, '');
    expect(decodeBookingResume(withExtra)).toBeNull();
  });

  it('aceita timestamps .NET com offset numérico e até 7 casas decimais', () => {
    for (const instant of [
      '2099-05-10T10:00:00+00:00',
      '2099-05-10T10:00:00+01:00',
      '2099-05-10T10:00:00.1234567Z',
      '2099-05-10T10:00+02:30',
    ]) {
      const encoded = encodeBookingResume({
        serviceId: 'svc-1',
        practitionerId: null,
        visitDate: '2099-05-10',
        selectedStartInstant: instant,
      });
      expect(decodeBookingResume(encoded!), instant).toMatchObject({
        selectedStartInstant: instant,
      });
    }
  });

  it('rejeita datas de calendário e horas inválidas mesmo com formato correcto', () => {
    const encode = (visitDate: string, instant: string) =>
      encodeBookingResume({
        serviceId: 'svc-1',
        practitionerId: null,
        visitDate,
        selectedStartInstant: instant,
      });
    for (const instant of [
      '2099-99-99T99:99:99Z',
      '2099-02-30T10:00:00Z',
      '2099-05-10T25:00:00Z',
      '2099-05-10T10:00:00+99:99',
      '2099-05-10T10:00:00.12345678Z',
    ]) {
      expect(decodeBookingResume(encode('2099-05-10', instant)!), instant).toBeNull();
    }
    expect(decodeBookingResume(encode('2099-02-30', '2099-05-10T10:00:00Z')!)).toBeNull();
    expect(decodeBookingResume(encode('2099-13-01', '2099-05-10T10:00:00Z')!)).toBeNull();
  });
});
