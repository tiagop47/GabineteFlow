import { estimateSms } from './sms-segments';

describe('Contagem de SMS (igual ao servidor)', () => {
  it('texto GSM-7: 160 num SMS, 153 por parte quando é maior', () => {
    expect(estimateSms('a'.repeat(160))).toEqual({
      encoding: 'GSM-7',
      segments: 1,
      unsupported: false,
    });
    expect(estimateSms('a'.repeat(161)).segments).toBe(2);
    // "€" ocupa dois lugares no GSM-7.
    expect(estimateSms('€'.repeat(80)).segments).toBe(1);
    expect(estimateSms('€'.repeat(81)).segments).toBe(2);
  });

  it('acentos portugueses fora do GSM-7 passam a UCS-2: 70 por SMS', () => {
    expect(estimateSms('Olá, a sua consulta está confirmada.').encoding).toBe('UCS-2');
    expect(estimateSms('á'.repeat(70)).segments).toBe(1);
    expect(estimateSms('á'.repeat(71)).segments).toBe(2);
  });

  it('emoji não pode ser enviado', () => {
    expect(estimateSms('Até amanhã 🙂').unsupported).toBe(true);
  });
});
