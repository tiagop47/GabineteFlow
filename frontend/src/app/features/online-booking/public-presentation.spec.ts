import {
  formatEquipmentFreeLabel,
  formatPublicAddress,
  formatPublicSlotRelative,
  safePublicBookingImageUrl,
  sanitizeTelHref,
} from './public-presentation';

describe('Apresentação pública de contactos e imagens', () => {
  it('formata os elementos da morada e omite os campos em branco', () => {
    expect(
      formatPublicAddress({
        addressLine: ' Rua Exemplo, 42 ',
        postalCode: ' 4000-100 ',
        city: ' Porto ',
      }),
    ).toBe('Rua Exemplo, 42, 4000-100 Porto');
    expect(formatPublicAddress({ addressLine: ' ', city: 'Porto' })).toBe('Porto');
    expect(formatPublicAddress({ addressLine: 'Rua Exemplo' })).toBe('Rua Exemplo');
    expect(formatPublicAddress(null)).toBe('');
  });

  it('normaliza números locais e internacionais para uma ligação tel', () => {
    expect(sanitizeTelHref(' +351 (912) 345-678 ')).toBe('tel:+351912345678');
    expect(sanitizeTelHref('22 333 44 55')).toBe('tel:223334455');
    expect(sanitizeTelHref(null)).toBeNull();
    expect(sanitizeTelHref('+')).toBeNull();
    expect(sanitizeTelHref('351+912')).toBeNull();
  });

  const origin = 'https://gabinete.example';
  const image = '/api/public/booking/espaco-exemplo/cover';

  it('aceita imagens públicas relativas e absolutas na origem da aplicação', () => {
    expect(safePublicBookingImageUrl(image, origin)).toBe(image);
    expect(safePublicBookingImageUrl(origin + image + '?v=2', origin)).toBe(image + '?v=2');
  });

  it.each([
    undefined,
    ' ',
    'http://[invalid',
    'http://gabinete.example' + image,
    'https://externo.invalid' + image,
    '//externo.invalid' + image,
    'https://user:password@gabinete.example' + image,
    'javascript:alert(1)',
    'data:image/png;base64,AAAA',
    '/api/team/private-photo',
    '/api/public/booking/../../team/private-photo',
    '/api/public/booking-other/cover',
  ])('recusa a imagem %s', (value) => {
    expect(safePublicBookingImageUrl(value, origin)).toBeNull();
  });

  it('formata a próxima vaga relativa em pt-PT (agora, hoje, amanhã e dia da semana)', () => {
    // 2026-11-23 is Monday 10:00 UTC (Europe/Lisbon = UTC in November)
    const now = Date.parse('2026-11-23T10:00:00Z');
    expect(formatEquipmentFreeLabel('2026-11-23T10:15:00Z', 'Europe/Lisbon', now)).toBe(
      'Livre agora',
    );
    expect(formatEquipmentFreeLabel('2026-11-23T15:30:00Z', 'Europe/Lisbon', now)).toBe(
      'Livre às 15:30',
    );
    expect(formatEquipmentFreeLabel('2026-11-24T09:00:00Z', 'Europe/Lisbon', now)).toBe(
      'Livre amanhã às 09:00',
    );
    expect(formatEquipmentFreeLabel('2026-11-27T10:30:00Z', 'Europe/Lisbon', now)).toBe(
      'Livre sexta às 10:30',
    );

    expect(formatPublicSlotRelative('2026-11-23T15:30:00Z', 'Europe/Lisbon', now)).toBe(
      'hoje às 15:30',
    );
    expect(formatPublicSlotRelative('2026-11-24T09:00:00Z', 'Europe/Lisbon', now)).toBe(
      'amanhã às 09:00',
    );
    expect(formatPublicSlotRelative('2026-11-27T10:30:00Z', 'Europe/Lisbon', now)).toBe(
      'sexta às 10:30',
    );
  });
});
