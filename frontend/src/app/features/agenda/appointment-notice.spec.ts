import { formatAppointmentNotice, resolveNoticeContactLinks } from './appointment-notice';

describe('formatAppointmentNotice', () => {
  it('indica aviso por SMS ou email quando foi agendado', () => {
    expect(formatAppointmentNotice({ channel: 'sms', status: 'scheduled' })).toBe(
      'Aviso por SMS agendado.',
    );
    expect(formatAppointmentNotice({ channel: 'email', status: 'scheduled' })).toBe(
      'Aviso por email agendado.',
    );
  });

  it('explica o motivo em PT-PT quando não há aviso automático', () => {
    expect(
      formatAppointmentNotice({ channel: 'sms', status: 'none', reason: 'opted_out' }),
    ).toContain('o cliente recusou avisos automáticos. Contacte o cliente.');
    expect(
      formatAppointmentNotice({ channel: null, status: 'none', reason: 'no_template' }),
    ).toContain('modelo automático não configurado. Contacte o cliente.');
    expect(
      formatAppointmentNotice({ channel: 'sms', status: 'none', reason: 'no_phone' }),
    ).toContain('o cliente não tem telemóvel válido. Contacte o cliente.');
    expect(
      formatAppointmentNotice({ channel: 'sms', status: 'none', reason: 'sms_disabled' }),
    ).toContain('o envio de SMS não está ativo. Contacte o cliente.');
  });

  it('gera links de telefone, WhatsApp e email para contacto manual', () => {
    const links = resolveNoticeContactLinks({ phone: '+351 912 345 678', email: 'a@b.pt' });
    expect(links.telHref).toBe('tel:+351 912 345 678');
    expect(links.whatsappHref).toBe('https://wa.me/351912345678');
    expect(links.mailtoHref).toBe('mailto:a@b.pt');
  });
});
