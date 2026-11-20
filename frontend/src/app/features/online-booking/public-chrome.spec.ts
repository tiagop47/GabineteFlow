import { capitalizeLabel, publicTimeZoneNote } from './public-chrome';

describe('Utilitários públicos (public-chrome)', () => {
  afterEach(() => vi.restoreAllMocks());

  it('omite a nota de fuso quando coincide com o navegador e devolve nome amigável quando difere', () => {
    const localZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    expect(publicTimeZoneNote(null)).toBeNull();
    expect(publicTimeZoneNote('   ')).toBeNull();
    expect(publicTimeZoneNote(localZone)).toBeNull();
    const otherZone = localZone === 'Atlantic/Azores' ? 'Europe/Lisbon' : 'Atlantic/Azores';
    expect(publicTimeZoneNote(otherZone)).toBe(
      otherZone === 'Europe/Lisbon' ? 'Horas de Lisboa' : 'Horas dos Açores',
    );
  });

  it('devolve o fuso do estabelecimento sem falhar se Intl.DateTimeFormat lançar erro', () => {
    vi.spyOn(Intl, 'DateTimeFormat').mockImplementation(() => {
      throw new RangeError('Intl indisponível');
    });
    expect(publicTimeZoneNote('Europe/Lisbon')).toBe('Horas de Lisboa');
    expect(publicTimeZoneNote('America/Sao_Paulo')).toBe('Horas de Sao Paulo');
  });

  it('capitaliza rótulos de data isolados em pt-PT', () => {
    expect(capitalizeLabel('quinta-feira, 15 de outubro')).toBe('Quinta-feira, 15 de outubro');
    expect(capitalizeLabel('')).toBe('');
  });
});
