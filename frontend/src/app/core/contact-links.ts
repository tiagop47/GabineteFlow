/** Manual contact shortcut. Never infers a country or inserts message content outside Communications. */
export function whatsappContactUrl(phone?: string | null): string | null {
  let value = phone?.trim().replace(/[\s()\-]/g, '') ?? '';
  if (value.startsWith('00')) value = '+' + value.slice(2);
  if (!/^\+[1-9][0-9]{7,14}$/.test(value)) return null;
  return `https://wa.me/${value.slice(1)}`;
}
