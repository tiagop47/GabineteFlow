/** Manual contact shortcut. Never infers a country or inserts message content outside Communications. */
export function whatsappContactUrl(phone?: string | null): string | null {
  let value = phone?.trim().replace(/[\s()\-]/g, '') ?? '';
  if (value.startsWith('00')) value = '+' + value.slice(2);
  if (!/^\+[1-9][0-9]{7,14}$/.test(value)) return null;
  return `https://wa.me/${value.slice(1)}`;
}

/** Neutral opening text for the platform support chat: never patient data or internal IDs. */
export const SUPPORT_WHATSAPP_TEXT = 'Olá, preciso de ajuda com o GabineteFlow.';

/** Links for the platform support contact set in the Admin (phones already E.164). */
export function supportContactLinks(contact: {
  phone?: string | null;
  whatsapp?: string | null;
  email?: string | null;
}): { whatsapp: string | null; phone: string | null; email: string | null } {
  const whatsapp = whatsappContactUrl(contact.whatsapp);
  const phone = contact.phone?.trim() ?? '';
  const email = contact.email?.trim() ?? '';
  const at = email.lastIndexOf('@');
  return {
    whatsapp: whatsapp && `${whatsapp}?text=${encodeURIComponent(SUPPORT_WHATSAPP_TEXT)}`,
    phone: /^\+[1-9][0-9]{7,14}$/.test(phone) ? `tel:${phone}` : null,
    email:
      at > 0 && at < email.length - 1
        ? `mailto:${encodeURIComponent(email.slice(0, at))}@${encodeURIComponent(email.slice(at + 1))}`
        : null,
  };
}
