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

export function estimateSms(text: string): SmsEstimate {
  let units = 0;
  let gsm = true;
  let unsupported = false;
  for (const character of text) {
    if (character.length > 1) unsupported = true;
    if (BASIC.includes(character)) units++;
    else if (EXTENDED.includes(character)) units += 2;
    else gsm = false;
  }
  if (!gsm) units = text.length;
  const single = gsm ? 160 : 70;
  const multi = gsm ? 153 : 67;
  let segments = units === 0 ? 0 : units <= single ? 1 : Math.ceil(units / multi);
  if (gsm && units > single) {
    // An extension character (escape + character) never splits across two SMS.
    segments = 1;
    let used = 0;
    for (const character of text) {
      const size = EXTENDED.includes(character) ? 2 : 1;
      if (used + size > multi) {
        segments++;
        used = 0;
      }
      used += size;
    }
  }
  return { encoding: gsm ? 'GSM-7' : 'UCS-2', segments, unsupported };
}
