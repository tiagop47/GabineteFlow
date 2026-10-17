import { dayRange, localInput, toInstant, weekStart } from './clinic-time';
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
  it('começa a semana à segunda, mesmo atravessando o ano', () =>
    expect(weekStart('2027-01-01')).toBe('2026-12-28'));
});
