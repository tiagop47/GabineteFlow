import { describe, expect, it } from 'vitest';
import {
  formatInternationalPhone,
  isValidNationalPhone,
  splitPhone,
  DEFAULT_COUNTRY_CODE,
} from './phone';

describe('Gestão e normalização de telefones internacionais', () => {
  it('predefine Portugal (+351) para valores nulos ou vazios', () => {
    expect(splitPhone(null)).toEqual({ code: DEFAULT_COUNTRY_CODE, number: '' });
    expect(splitPhone('')).toEqual({ code: DEFAULT_COUNTRY_CODE, number: '' });
  });

  it('extrai indicativo português quando o número já está em formato E.164', () => {
    expect(splitPhone('+351912345678')).toEqual({ code: '+351', number: '912345678' });
  });

  it('extrai indicativos internacionais de outros países', () => {
    expect(splitPhone('+34612345678')).toEqual({ code: '+34', number: '612345678' });
    expect(splitPhone('+33612345678')).toEqual({ code: '+33', number: '612345678' });
    expect(splitPhone('+447123456789')).toEqual({ code: '+44', number: '7123456789' });
    expect(splitPhone('+244923456789')).toEqual({ code: '+244', number: '923456789' });
  });

  it('converte 00 em + e extrai o indicativo', () => {
    expect(splitPhone('00351912345678')).toEqual({ code: '+351', number: '912345678' });
  });

  it('atribui indicativo predefinido de Portugal a números legados sem indicativo', () => {
    expect(splitPhone('912345678')).toEqual({ code: '+351', number: '912345678' });
    expect(splitPhone('213456789')).toEqual({ code: '+351', number: '213456789' });
  });

  it('combina indicativo e número nacional em formato internacional E.164', () => {
    expect(formatInternationalPhone('+351', '912 345 678')).toBe('+351912345678');
    expect(formatInternationalPhone('+34', '612-345-678')).toBe('+34612345678');
    expect(formatInternationalPhone('+351', '')).toBeNull();
    expect(formatInternationalPhone('+351', null)).toBeNull();
  });

  it('valida números nacionais para Portugal e outros países', () => {
    expect(isValidNationalPhone('+351', '912345678')).toBe(true);
    expect(isValidNationalPhone('+351', '213456789')).toBe(true);
    expect(isValidNationalPhone('+351', '12345')).toBe(false); // Curto
    expect(isValidNationalPhone('+351', '9123456789')).toBe(false); // Demasiados dígitos
    expect(isValidNationalPhone('+34', '612345678')).toBe(true);
    expect(isValidNationalPhone('+34', '123')).toBe(false);
  });
});
