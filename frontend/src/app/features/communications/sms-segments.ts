/** Same rule as the server (GabineteFlow.Communications.SmsSegmentEstimator, uSendit API spec 5.1.2):
 * GSM-7 160/153 characters per SMS, UCS-2 70/67. Portuguese "á", "í", "ó", "ã", "õ", "ç"… are outside GSM-7. */
const BASIC =
  '@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !"#¤%&\'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà';
const EXTENDED = '\f^{}\\[~]|€';

export interface SmsEstimate {
  encoding: 'GSM-7' | 'UCS-2';
  segments: number;
  /** Emoji and other characters beyond UCS-2 cannot be sent. */
  unsupported: boolean;
}

function scanSmsCharacters(text: string) {
  let units = 0;
  let gsm = true;
  let unsupported = false;
  for (const character of text) {
    if (character.length > 1) unsupported = true;
    if (BASIC.includes(character)) units++;
    else if (EXTENDED.includes(character)) units += 2;
    else gsm = false;
  }
  return { units: gsm ? units : text.length, gsm, unsupported };
}

function countGsmMultipartSegments(text: string, limit: number): number {
  // An extension character (escape + character) never splits across two SMS.
  let segments = 1;
  let used = 0;
  for (const character of text) {
    const size = EXTENDED.includes(character) ? 2 : 1;
    if (used + size > limit) {
      segments++;
      used = 0;
    }
    used += size;
  }
  return segments;
}

export function estimateSms(text: string): SmsEstimate {
  const { units, gsm, unsupported } = scanSmsCharacters(text);
  const single = gsm ? 160 : 70;
  const multi = gsm ? 153 : 67;
  let segments: number;
  if (units === 0) segments = 0;
  else if (units <= single) segments = 1;
  else segments = gsm ? countGsmMultipartSegments(text, multi) : Math.ceil(units / multi);
  return { encoding: gsm ? 'GSM-7' : 'UCS-2', segments, unsupported };
}
