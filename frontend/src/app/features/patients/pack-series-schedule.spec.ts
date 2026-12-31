import { describe, expect, it } from 'vitest';
import { draftToIsoInstant, generateSeriesDrafts } from './pack-series-schedule';

describe('generateSeriesDrafts', () => {
  it('gera slots semanais a partir da data inicial', () => {
    expect(generateSeriesDrafts('2026-01-05', '10:00', 3, 'weekly')).toEqual([
      { date: '2026-01-05', time: '10:00' },
      { date: '2026-01-12', time: '10:00' },
      { date: '2026-01-19', time: '10:00' },
    ]);
  });

  it('suporta cadência quinzenal e diária', () => {
    expect(generateSeriesDrafts('2026-01-05', '09:30', 2, 'biweekly')).toEqual([
      { date: '2026-01-05', time: '09:30' },
      { date: '2026-01-19', time: '09:30' },
    ]);
    expect(generateSeriesDrafts('2026-01-05', '09:30', 3, 'daily')).toEqual([
      { date: '2026-01-05', time: '09:30' },
      { date: '2026-01-06', time: '09:30' },
      { date: '2026-01-07', time: '09:30' },
    ]);
  });

  it('limita a contagem a inteiros não negativos', () => {
    expect(generateSeriesDrafts('2026-01-05', '10:00', 0, 'weekly')).toEqual([]);
    expect(generateSeriesDrafts('2026-01-05', '10:00', 2.9, 'weekly')).toHaveLength(2);
  });
});

describe('draftToIsoInstant', () => {
  it('converte a hora local no fuso da clínica', () => {
    expect(draftToIsoInstant({ date: '2026-01-05', time: '10:00' }, 'Europe/Lisbon')).toBe(
      '2026-01-05T10:00:00Z',
    );
  });

  it('preserva a hora de parede na mudança para hora de verão (Europa/Lisbon)', () => {
    // 2026-03-29 é o último domingo de março: às 01:00 passa de UTC+0 para UTC+1,
    // por isso o mesmo 10:00 local dá instantes UTC diferentes nos dois lados.
    expect(draftToIsoInstant({ date: '2026-03-28', time: '10:00' }, 'Europe/Lisbon')).toBe(
      '2026-03-28T10:00:00Z',
    );
    expect(draftToIsoInstant({ date: '2026-03-29', time: '10:00' }, 'Europe/Lisbon')).toBe(
      '2026-03-29T09:00:00Z',
    );
  });

  it('preserva a hora de parede na mudança para hora de inverno', () => {
    // 2026-10-25 é o último domingo de outubro: às 02:00 volta de UTC+1 para UTC+0.
    expect(draftToIsoInstant({ date: '2026-10-24', time: '10:00' }, 'Europe/Lisbon')).toBe(
      '2026-10-24T09:00:00Z',
    );
    expect(draftToIsoInstant({ date: '2026-10-25', time: '10:00' }, 'Europe/Lisbon')).toBe(
      '2026-10-25T10:00:00Z',
    );
  });

  it('devolve null para datas ou horas inválidas', () => {
    expect(draftToIsoInstant({ date: 'não-é-data', time: '10:00' }, 'Europe/Lisbon')).toBeNull();
    expect(draftToIsoInstant({ date: '2026-01-05', time: '25:99' }, 'Europe/Lisbon')).toBeNull();
  });

  it('devolve null para horas inexistentes na mudança para hora de verão', () => {
    // 2026-03-29 em Lisboa: à(s) 01:00 UTC o relógio salta de 01:00 para 02:00 locais,
    // por isso as 01:30 locais não existem; as 02:30 já são UTC+1.
    expect(draftToIsoInstant({ date: '2026-03-29', time: '01:30' }, 'Europe/Lisbon')).toBeNull();
    expect(draftToIsoInstant({ date: '2026-03-29', time: '02:30' }, 'Europe/Lisbon')).toBe(
      '2026-03-29T01:30:00Z',
    );
  });

  it('devolve null para horas ambíguas na mudança para hora de inverno', () => {
    // 2026-10-25 em Lisboa: à(s) 01:00 UTC o relógio recua de 02:00 para 01:00 locais,
    // por isso as 01:30 locais ocorrem duas vezes e são rejeitadas.
    expect(draftToIsoInstant({ date: '2026-10-25', time: '01:30' }, 'Europe/Lisbon')).toBeNull();
  });
});
