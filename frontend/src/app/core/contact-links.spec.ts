import { SUPPORT_WHATSAPP_TEXT, supportContactLinks, whatsappContactUrl } from './contact-links';

describe('Contacto manual com indicativo explícito', () => {
  it('normaliza números internacionais sem alterar o país', () => {
    expect(whatsappContactUrl(' +351 (912) 345-678 ')).toBe('https://wa.me/351912345678');
    expect(whatsappContactUrl('0044 7700 900123')).toBe('https://wa.me/447700900123');
    expect(whatsappContactUrl('+34 612345678')).toBe('https://wa.me/34612345678');
  });
  it('recusa números locais e contactos inválidos sem presumir +351', () => {
    for (const phone of [
      null,
      undefined,
      '',
      '912345678',
      '351912345678',
      '+351abc',
      '+012345678',
      '+351912345678?text=x',
    ])
      expect(whatsappContactUrl(phone)).toBeNull();
  });
  it('não inclui dados clínicos ou uma mensagem fabricada no URL', () => {
    expect(new URL(whatsappContactUrl('+351912345678')!).search).toBe('');
  });
});

describe('Contacto de suporte da plataforma', () => {
  it('abre o WhatsApp só com o texto neutro e liga/escreve para os contactos configurados', () => {
    const links = supportContactLinks({
      phone: '+351210000000',
      whatsapp: '+351910000000',
      email: 'suporte+app@example.test',
    });
    const whatsapp = new URL(links.whatsapp!);
    expect(whatsapp.origin + whatsapp.pathname).toBe('https://wa.me/351910000000');
    expect(whatsapp.search.startsWith('?text=') && !whatsapp.search.includes('&')).toBe(true);
    expect(whatsapp.searchParams.get('text')).toBe(SUPPORT_WHATSAPP_TEXT);
    expect(links.phone).toBe('tel:+351210000000');
    expect(links.email).toBe('mailto:suporte%2Bapp@example.test');
  });
  it('omite canais em falta ou que não sejam seguros para um link', () => {
    expect(supportContactLinks({})).toEqual({ whatsapp: null, phone: null, email: null });
    expect(
      supportContactLinks({ phone: '210000000', whatsapp: 'abc', email: 'sem-arroba' }),
    ).toEqual({ whatsapp: null, phone: null, email: null });
    expect(supportContactLinks({ email: 'a@b.pt?cc=x@y.pt' }).email).toBe(
      'mailto:a%40b.pt%3Fcc%3Dx@y.pt',
    );
  });
});
