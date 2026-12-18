// How numbers and counts are written for people across the app (pt-PT).
// Dates and times live in clinic-time.ts because they depend on the clinic time zone.

const eurosFormatter = new Intl.NumberFormat('pt-PT', { style: 'currency', currency: 'EUR' });

/** Money as shown everywhere in the app: 1234,5 → "1234,50 €". */
export function euros(value: number): string {
  return eurosFormatter.format(value);
}

/** A count with the word that agrees with it: (1, 'sessão', 'sessões') → "1 sessão". */
export function countLabel(count: number, singular: string, plural: string): string {
  return `${count} ${count === 1 ? singular : plural}`;
}
