import { buildWhatsAppConfirmationUrl, normalizeWhatsAppPhone } from './whatsapp-link';

function messageOf(url: string | null): string {
  expect(url).not.toBeNull();
  return decodeURIComponent(url!.split('text=')[1]);
}

describe('normalizeWhatsAppPhone', () => {
  it('normaliza números portugueses de 9 dígitos com indicativo por omissão', () => {
    expect(normalizeWhatsAppPhone('912 000 001')).toBe('351912000001');
    expect(normalizeWhatsAppPhone('912-000-001')).toBe('351912000001');
    expect(normalizeWhatsAppPhone('(912) 000.001')).toBe('351912000001');
    expect(normalizeWhatsAppPhone('912345678')).toBe('351912345678');
  });

  it('respeita o + e o prefixo 00 sem voltar a prefixar o indicativo', () => {
    expect(normalizeWhatsAppPhone('+351 912 000 001')).toBe('351912000001');
    expect(normalizeWhatsAppPhone('0044 7700 900123')).toBe('447700900123');
    expect(normalizeWhatsAppPhone('+34 612345678')).toBe('34612345678');
    expect(normalizeWhatsAppPhone('+298 123456')).toBe('298123456');
    expect(normalizeWhatsAppPhone('+351912000')).toBe('351912000');
  });

  it('rejeita lixo, letras e números nacionais inválidos', () => {
    for (const value of [
      null,
      undefined,
      '',
      'abc',
      'javascript:alert(912345678)',
      'abc912345678',
      '912345678 ext 12',
      '912000001abc',
      '123',
      '123456789',
      '2125551234',
      '351912345678',
      '+351abc',
      '+0123456789',
      '9+12345678',
      '++351912345678',
      '1234567890123456',
    ]) {
      expect(normalizeWhatsAppPhone(value)).toBeNull();
    }
  });

  it('permite indicativo por parâmetro', () => {
    expect(normalizeWhatsAppPhone('912345678', '34')).toBe('34912345678');
  });
});

describe('buildWhatsAppConfirmationUrl', () => {
  const base = {
    phone: '912000001',
    patientName: 'Maria Silva',
    startsAt: '2026-11-09T09:00:00Z',
    timeZone: 'Europe/Lisbon',
    kind: 'pending-request' as const,
  };

  it('devolve null quando o telefone é inválido', () => {
    expect(buildWhatsAppConfirmationUrl({ ...base, phone: '123' })).toBeNull();
  });

  it('constrói URL para pedido pendente', () => {
    const url = buildWhatsAppConfirmationUrl(base);
    expect(url).toContain('https://wa.me/351912000001?text=');
    const message = messageOf(url);
    expect(message).toContain('Olá Maria,');
    expect(message).toContain('recebemos o seu pedido de marcação');
    expect(message).toContain('no nosso gabinete');
    expect(message).not.toContain('no no nosso gabinete');
  });

  it('constrói URL para marcação agendada com clínica', () => {
    const url = buildWhatsAppConfirmationUrl({
      phone: '+351912345678',
      patientName: 'Dr. Ana Costa',
      startsAt: '2030-01-07T10:00:00Z',
      timeZone: 'Europe/Lisbon',
      clinicName: 'Clínica Saúde',
      kind: 'appointment',
    });
    expect(url).toContain('https://wa.me/351912345678?text=');
    const message = messageOf(url);
    expect(message).toContain('Olá Ana,');
    expect(message).toContain('confirmamos a sua marcação');
    expect(message).toContain('em Clínica Saúde');
    expect(message).not.toContain('no Clínica');
    expect(message.endsWith('Até breve!')).toBe(true);
  });

  it.each(['https', 'http'])('inclui um link %s apenas nas marcações', (scheme) => {
    const confirmationUrl = `${scheme}://gabinete.example/confirmar/a%2Fb`;
    const input = { ...base, confirmationUrl };
    const message = messageOf(buildWhatsAppConfirmationUrl({ ...input, kind: 'appointment' }));
    expect(message).toContain(`Pode confirmar ou pedir remarcação aqui: ${confirmationUrl}`);
    expect(messageOf(buildWhatsAppConfirmationUrl(input))).not.toContain(confirmationUrl);
    expect(messageOf(buildWhatsAppConfirmationUrl({ ...input, kind: 'proposal' }))).not.toContain(
      confirmationUrl,
    );
  });

  it.each([
    'javascript:alert(1)',
    '//gabinete.example/confirmar/abc',
    'https://',
    'https://gabinete.example/abc\ntexto',
    'https://gabinete.example/abc\u0000',
    'https://gabinete.example/abc\u202E',
    'https://gabinete.example/abc texto',
    'https://gabinete.example@outro.example/',
  ])('mantém a mensagem original se o link for inválido (%#)', (confirmationUrl) => {
    const input = { ...base, kind: 'appointment' as const };
    expect(buildWhatsAppConfirmationUrl({ ...input, confirmationUrl })).toBe(
      buildWhatsAppConfirmationUrl(input),
    );
  });

  it('omite o nome quando vazio', () => {
    const message = messageOf(buildWhatsAppConfirmationUrl({ ...base, patientName: '' }));
    expect(message).toContain('Olá,');
  });

  it('remove títulos PT-PT antes do primeiro nome', () => {
    const cases: Array<[string, string]> = [
      ['Dra. Ana Costa', 'Olá Ana,'],
      ['Dr.ª Ana Costa', 'Olá Ana,'],
      ['Sr. Dr. João Silva', 'Olá João,'],
      ['Dragan Petrov', 'Olá Dragan,'],
      ['Drake Silva', 'Olá Drake,'],
      ['Srinivas Rao', 'Olá Srinivas,'],
      ['Profírio Lopes', 'Olá Profírio,'],
    ];
    for (const [patientName, greeting] of cases) {
      const message = messageOf(buildWhatsAppConfirmationUrl({ ...base, patientName }));
      expect(message).toContain(greeting);
    }
  });

  it('não inclui serviço, notas clínicas nem NIF na mensagem', () => {
    const input = {
      ...base,
      clinicName: 'Gabinete',
      serviceName: 'Avaliação',
      notes: 'nota clínica secreta',
      nif: '123456789',
    };
    const message = messageOf(buildWhatsAppConfirmationUrl(input));
    expect(message).not.toContain('Avaliação');
    expect(message).not.toContain('nota clínica');
    expect(message).not.toContain('123456789');
  });

  it('ignora message injetado por chamadores', () => {
    const input = { ...base, message: 'TEXTO INJETADO' };
    const message = messageOf(buildWhatsAppConfirmationUrl(input));
    expect(message).not.toContain('TEXTO INJETADO');
  });

  it('devolve null sem startsAt ou com data/fuso inválidos', () => {
    expect(buildWhatsAppConfirmationUrl({ ...base, startsAt: '' })).toBeNull();
    expect(buildWhatsAppConfirmationUrl({ ...base, startsAt: 'invalid' })).toBeNull();
    expect(buildWhatsAppConfirmationUrl({ ...base, timeZone: 'Fuso/Inexistente' })).toBeNull();
  });

  it('funciona noutros fusos horários', () => {
    const url = buildWhatsAppConfirmationUrl({
      ...base,
      startsAt: '2026-11-09T09:00:00Z',
      timeZone: 'Atlantic/Azores',
    });
    const message = messageOf(url);
    expect(message).toContain('08:00');
  });

  it('sanitiza controlos C0/C1 e BiDi no nome', () => {
    const dirty = 'Maria' + String.fromCharCode(0x07, 0x85, 0x202e, 0x2066) + 'Silva';
    const message = messageOf(buildWhatsAppConfirmationUrl({ ...base, patientName: dirty }));
    expect(message).toContain('Olá Maria');
    const banned = new RegExp(
      '[' +
        String.fromCharCode(0x00) +
        '-' +
        String.fromCharCode(0x1f) +
        String.fromCharCode(0x7f) +
        '-' +
        String.fromCharCode(0x9f) +
        String.fromCharCode(0x202a) +
        '-' +
        String.fromCharCode(0x202e) +
        String.fromCharCode(0x2066) +
        '-' +
        String.fromCharCode(0x2069) +
        ']',
    );
    expect(message).not.toMatch(banned);
  });

  it('constrói URL para proposta de horário', () => {
    const message = messageOf(
      buildWhatsAppConfirmationUrl({
        ...base,
        kind: 'proposal',
        startsAt: '2099-05-12T10:00:00Z',
      }),
    );
    expect(message).toContain('propusemos um novo horário');
    expect(message).toContain('Área de cliente');
    expect(message).not.toContain('recebemos o seu pedido');
  });
});
