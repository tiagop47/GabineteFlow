import { whatsappContactUrl } from './contact-links';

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
