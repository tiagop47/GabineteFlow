export interface CountryDialCode {
  code: string;
  name: string;
  flag: string;
  placeholder: string;
}

export const COUNTRY_DIAL_CODES: CountryDialCode[] = [
  { code: '+351', name: 'Portugal', flag: '🇵🇹', placeholder: '912 345 678' },
  { code: '+34', name: 'Espanha', flag: '🇪🇸', placeholder: '612 345 678' },
  { code: '+33', name: 'França', flag: '🇫🇷', placeholder: '6 12 34 56 78' },
  { code: '+44', name: 'Reino Unido', flag: '🇬🇧', placeholder: '7123 456789' },
  { code: '+41', name: 'Suíça', flag: '🇨🇭', placeholder: '78 123 45 67' },
  { code: '+49', name: 'Alemanha', flag: '🇩🇪', placeholder: '151 23456789' },
  { code: '+55', name: 'Brasil', flag: '🇧🇷', placeholder: '11 91234-5678' },
  { code: '+244', name: 'Angola', flag: '🇦🇴', placeholder: '923 456 789' },
  { code: '+258', name: 'Moçambique', flag: '🇲🇿', placeholder: '84 123 4567' },
  { code: '+1', name: 'EUA / Canadá', flag: '🇺🇸', placeholder: '202 555 0123' },
];

export const DEFAULT_COUNTRY_CODE = '+351';

/**
 * Splits an existing phone string into its dial code and national number.
 * Defaults to Portugal (+351) when no international prefix is present.
 */
export function splitPhone(phone: string | null | undefined): { code: string; number: string } {
  if (!phone) return { code: DEFAULT_COUNTRY_CODE, number: '' };
  const cleaned = phone.trim();
  if (cleaned.startsWith('+')) {
    for (const c of COUNTRY_DIAL_CODES) {
      if (cleaned.startsWith(c.code)) {
        return { code: c.code, number: cleaned.slice(c.code.length).replace(/[\s().-]/g, '') };
      }
    }
    const match = cleaned.match(/^(\+\d{1,4})(\d+)$/);
    if (match) return { code: match[1], number: match[2] };
    return { code: DEFAULT_COUNTRY_CODE, number: cleaned.replace(/[\s().-]/g, '') };
  }
  if (cleaned.startsWith('00')) {
    return splitPhone('+' + cleaned.slice(2));
  }
  return { code: DEFAULT_COUNTRY_CODE, number: cleaned.replace(/[\s().-]/g, '') };
}

/**
 * Combines dial code and national number into normalized E.164 international format.
 */
export function formatInternationalPhone(
  code: string,
  nationalNumber: string | null | undefined,
): string | null {
  if (!nationalNumber) return null;
  const num = nationalNumber.replace(/[\s().-]/g, '');
  if (!num) return null;
  if (num.startsWith('+')) return num;
  if (num.startsWith('00')) return '+' + num.slice(2);
  if (!/^\d/.test(num)) return nationalNumber.trim();
  const cleanCode = code.startsWith('+') ? code : '+' + code;
  return `${cleanCode}${num}`;
}

/**
 * Validates national number given the selected country dial code.
 */
export function isValidNationalPhone(
  code: string,
  nationalNumber: string | null | undefined,
): boolean {
  if (!nationalNumber) return false;
  const num = nationalNumber.replace(/[\s().-]/g, '');
  if (code === '+351') {
    // Portuguese numbers: 9 digits, typically mobile (9x) or landline (2x)
    return /^[289]\d{8}$/.test(num);
  }
  return /^\d{6,14}$/.test(num);
}
