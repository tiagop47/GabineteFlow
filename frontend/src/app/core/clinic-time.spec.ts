import {
  dateTimeLabel,
  dayRange,
  instantDateLabel,
  localInput,
  timeLabel,
  timeZoneLabel,
  toInstant,
  weekStart,
} from './clinic-time';
describe('Horários do gabinete', () => {
  it('converte o horário de Lisboa sem depender do fuso do browser', () => {
    expect(toInstant('2026-10-02T15:00', 'Europe/Lisbon')).toBe('2026-10-02T14:00:00Z');
    expect(localInput('2026-10-02T14:00:00Z', 'Europe/Lisbon')).toBe('2026-10-02T15:00');
  });
  it('rejeita uma hora inexistente na mudança da hora', () =>
    expect(() => toInstant('2026-03-29T01:30', 'Europe/Lisbon')).toThrow(RangeError));
  it('rejeita uma hora ambígua na mudança da hora', () =>
    expect(() => toInstant('2026-10-25T01:30', 'Europe/Lisbon')).toThrow(RangeError));
  it('consulta o dia de 23 horas completo', () => {
    const range = dayRange('2026-03-29', 1, 'Europe/Lisbon');
    expect((Date.parse(range.to) - Date.parse(range.from)) / 3600000).toBe(23);
  });
  it('consulta o dia de 25 horas completo', () => {
    const range = dayRange('2026-10-25', 1, 'Europe/Lisbon');
    expect((Date.parse(range.to) - Date.parse(range.from)) / 3600000).toBe(25);
  });
  it('reutiliza a formatação para o mesmo fuso e distingue opções e fusos', () => {
    const DateTimeFormat = Intl.DateTimeFormat;
    const formatter = vi.spyOn(Intl, 'DateTimeFormat').mockImplementation(function (...args) {
      return new DateTimeFormat(...args);
    });
    try {
      const before = '2026-03-29T00:30:00Z';
      const after = '2026-03-29T01:30:00Z';
      const zone = 'Atlantic/Canary';
      expect(timeLabel(before, zone)).toBe('00:30');
      expect(timeLabel(after, zone)).toBe('02:30');
      expect(instantDateLabel(after, zone)).toBe('domingo, 29 de março');
      expect(timeLabel(after, 'Atlantic/Cape_Verde')).toBe('00:30');
      expect(formatter).toHaveBeenCalledTimes(3);
    } finally {
      formatter.mockRestore();
    }
  });
  it('escreve data e hora no fuso do gabinete, sem segundos', () => {
    expect(dateTimeLabel('2026-11-01T22:15:30Z', 'Europe/Lisbon')).toBe('01/11/2026, 22:15');
    expect(dateTimeLabel('2026-11-01T22:15:30Z', 'Asia/Tokyo')).toBe('02/11/2026, 07:15');
  });
  it('nomeia o fuso em linguagem corrente, também fora de Portugal', () => {
    expect(timeZoneLabel('Atlantic/Azores')).toBe('Hora dos Açores');
    expect(timeZoneLabel('America/Sao_Paulo')).toBe('Hora de Sao Paulo');
  });
  it('começa a semana à segunda, mesmo atravessando o ano', () =>
    expect(weekStart('2027-01-01')).toBe('2026-12-28'));
});
