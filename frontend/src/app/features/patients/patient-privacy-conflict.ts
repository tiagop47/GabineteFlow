export interface CommunicationPreferences {
  transactionalSmsAllowed: boolean;
  transactionalEmailAllowed: boolean;
  promotionalSmsConsent: boolean;
  promotionalEmailConsent: boolean;
  birthdaySmsAllowed: boolean;
  updatedAt: string | null;
  updatedBy: string | null;
  version: number;
}

export const PREFERENCE_KEYS = [
  'transactionalSmsAllowed',
  'transactionalEmailAllowed',
  'birthdaySmsAllowed',
  'promotionalSmsConsent',
  'promotionalEmailConsent',
] as const;

export type PreferenceKey = (typeof PREFERENCE_KEYS)[number];

export interface PreferenceField {
  key: PreferenceKey;
  label: string;
}

export const PREFERENCE_FIELDS: readonly PreferenceField[] = [
  { key: 'transactionalSmsAllowed', label: 'SMS sobre marcações' },
  { key: 'transactionalEmailAllowed', label: 'Email sobre marcações' },
  { key: 'birthdaySmsAllowed', label: 'SMS de aniversário' },
  { key: 'promotionalSmsConsent', label: 'Campanhas por SMS' },
  { key: 'promotionalEmailConsent', label: 'Campanhas por email' },
];

export interface PreferenceMergeResult {
  merged: CommunicationPreferences;
  conflicts: PreferenceField[];
  edited: Set<PreferenceKey>;
}

/**
 * Merges a locally edited draft with the latest server snapshot after a 412.
 * Fields the user edited keep the local value unless the draft already matches
 * the server; when the server also changed the field since the baseline, the
 * field is reported as a conflict for explicit resolution. Pure: inputs are
 * never mutated.
 */
export function mergeCommunicationPreferences(
  baseline: CommunicationPreferences,
  draft: CommunicationPreferences,
  latest: CommunicationPreferences,
  edited: ReadonlySet<PreferenceKey>,
): PreferenceMergeResult {
  const merged = { ...latest };
  const conflicts: PreferenceField[] = [];
  const nextEdited = new Set<PreferenceKey>(edited);
  for (const field of PREFERENCE_FIELDS) {
    const key = field.key;
    if (!nextEdited.has(key)) continue;
    if (baseline[key] !== latest[key]) conflicts.push(field);
    if (draft[key] === latest[key]) nextEdited.delete(key);
    else merged[key] = draft[key];
  }
  return { merged, conflicts, edited: nextEdited };
}
