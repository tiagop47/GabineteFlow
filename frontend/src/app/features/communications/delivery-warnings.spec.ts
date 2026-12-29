import type { CommunicationSettings, MessageTemplate } from './communications.api';
import {
  settingsDisableWarnings,
  templateDeliveryWarnings,
  type SettingsDraft,
} from './delivery-warnings';

const template = (over: Partial<MessageTemplate> = {}): MessageTemplate => ({
  id: 't1',
  name: 'Lembrete',
  channel: 'sms',
  subject: null,
  body: 'Olá {{nome_paciente}}',
  active: true,
  version: 1,
  updatedAt: '2026-10-18T10:00:00Z',
  ...over,
});

const settings = (over: Partial<CommunicationSettings> = {}): CommunicationSettings => ({
  saved: true,
  smsEnabled: true,
  emailEnabled: true,
  birthdaySmsEnabled: true,
  smsSender: 'Gabinete',
  confirmationTemplateId: null,
  reminderTemplateId: null,
  reminderHoursBefore: 24,
  rescheduleTemplateId: null,
  cancellationTemplateId: null,
  quietHoursStart: null,
  quietHoursEnd: null,
  version: 1,
  ...over,
});

const draft = (over: Record<string, string | number | boolean> = {}): SettingsDraft => ({
  birthdaySmsEnabled: true,
  smsEnabled: true,
  emailEnabled: true,
  ...over,
});

describe('Avisos de entrega de modelos', () => {
  it('sem definições guardadas não há avisos', () => {
    expect(
      templateDeliveryWarnings(null, template(), true, true, 'email'),
    ).toEqual([]);
    expect(settingsDisableWarnings(null, draft(), [])).toEqual([]);
  });

  it('desativar um modelo usado num evento automático avisa', () => {
    const saved = settings({ reminderTemplateId: 't1' });
    const warnings = templateDeliveryWarnings(saved, template(), true, false, 'sms');
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('Lembrete antes da marcação');
  });

  it('modelo não usado por eventos não gera avisos', () => {
    expect(
      templateDeliveryWarnings(settings(), template(), true, true, 'email'),
    ).toEqual([]);
  });

  it('mudança de canal avisada quando o novo canal está ligado', () => {
    const saved = settings({ confirmationTemplateId: 't1' });
    const warnings = templateDeliveryWarnings(saved, template(), false, true, 'email');
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('passa de SMS para Email');
  });

  it('mudança para canal desligado explica que o envio deixa de sair', () => {
    const saved = settings({
      confirmationTemplateId: 't1',
      emailEnabled: false,
    });
    const warnings = templateDeliveryWarnings(saved, template(), false, true, 'email');
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('deixa de sair');
  });

  it('canal de origem desligado não gera aviso de mudança', () => {
    const saved = settings({ confirmationTemplateId: 't1', smsEnabled: false });
    expect(
      templateDeliveryWarnings(saved, template(), false, true, 'email'),
    ).toEqual([]);
  });
});

describe('Avisos de envios automáticos desligados', () => {
  it('desligar o aniversário avisa', () => {
    const warnings = settingsDisableWarnings(settings(), draft({ birthdaySmsEnabled: false }), []);
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('aniversário');
  });

  it('desligar o SMS avisa dos automáticos e arrasta o aniversário', () => {
    const warnings = settingsDisableWarnings(settings(), draft({ smsEnabled: false }), []);
    expect(warnings).toHaveLength(2);
    expect(warnings[0]).toContain('SMS automáticos');
    expect(warnings[1]).toContain('canal SMS fica desligado');
  });

  it('desligar o SMS sem aniversário ativo não duplica o aviso', () => {
    const warnings = settingsDisableWarnings(
      settings({ birthdaySmsEnabled: false }),
      draft({ smsEnabled: false, birthdaySmsEnabled: false }),
      [],
    );
    expect(warnings).toHaveLength(1);
  });

  it('desligar o email avisa', () => {
    const warnings = settingsDisableWarnings(settings(), draft({ emailEnabled: false }), []);
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('emails automáticos');
  });

  it('remover o modelo de um evento avisa que fica sem modelo', () => {
    const saved = settings({ reminderTemplateId: 't1' });
    const warnings = settingsDisableWarnings(saved, draft({ reminderTemplateId: '' }), [
      template(),
    ]);
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('fica sem modelo');
  });

  it('trocar o modelo do evento para outro canal avisa da mudança', () => {
    const saved = settings({ reminderTemplateId: 't1' });
    const warnings = settingsDisableWarnings(
      saved,
      draft({ reminderTemplateId: 't2' }),
      [template(), template({ id: 't2', channel: 'email' })],
    );
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toContain('passa de SMS para Email');
  });

  it('mesmo modelo e canal não avisa', () => {
    const saved = settings({ reminderTemplateId: 't1' });
    const warnings = settingsDisableWarnings(saved, draft({ reminderTemplateId: 't1' }), [
      template(),
    ]);
    expect(warnings).toEqual([]);
  });
});
