import {
  CommunicationPreferences,
  mergeCommunicationPreferences,
  PreferenceKey,
} from './patient-privacy-conflict';

function preferences(overrides: Partial<CommunicationPreferences> = {}): CommunicationPreferences {
  return {
    transactionalSmsAllowed: true,
    transactionalEmailAllowed: true,
    birthdaySmsAllowed: true,
    promotionalSmsConsent: false,
    promotionalEmailConsent: false,
    updatedAt: null,
    updatedBy: null,
    version: 1,
    ...overrides,
  };
}

describe('mergeCommunicationPreferences', () => {
  it('sem edições locais fica exatamente com a versão do servidor', () => {
    const latest = preferences({
      transactionalSmsAllowed: false,
      version: 2,
      updatedAt: '2026-01-01T00:00:00Z',
    });
    const result = mergeCommunicationPreferences(latest, latest, latest, new Set());

    expect(result.merged).toEqual(latest);
    expect(result.conflicts).toEqual([]);
    expect(result.edited.size).toBe(0);
  });

  it('preserva a edição local em campos que o servidor não alterou', () => {
    const baseline = preferences();
    const draft = preferences({ promotionalSmsConsent: true });
    const latest = preferences({ transactionalEmailAllowed: false, version: 2 });

    const result = mergeCommunicationPreferences(
      baseline,
      draft,
      latest,
      new Set<PreferenceKey>(['promotionalSmsConsent']),
    );

    expect(result.merged.promotionalSmsConsent).toBe(true);
    expect(result.merged.transactionalEmailAllowed).toBe(false);
    expect(result.merged.version).toBe(2);
    expect(result.conflicts).toEqual([]);
    expect(result.edited.has('promotionalSmsConsent')).toBe(true);
  });

  it('sinaliza conflito quando o servidor mudou o mesmo campo editado', () => {
    const baseline = preferences();
    const draft = preferences({ transactionalSmsAllowed: false });
    const latest = preferences({ transactionalSmsAllowed: false, version: 2 });

    const result = mergeCommunicationPreferences(
      baseline,
      draft,
      latest,
      new Set<PreferenceKey>(['transactionalSmsAllowed']),
    );

    expect(result.conflicts.map((field) => field.key)).toEqual(['transactionalSmsAllowed']);
    expect(result.merged.transactionalSmsAllowed).toBe(false);
    // O rascunho já coincide com o servidor: a edição deixa de contar como pendente,
    // mas o conflito continua visível até ser resolvido explicitamente.
    expect(result.edited.has('transactionalSmsAllowed')).toBe(false);
  });

  it('mantém a edição pendente quando o rascunho difere do valor atual do servidor', () => {
    const baseline = preferences();
    const draft = preferences({ transactionalSmsAllowed: false });
    const latest = preferences({
      transactionalSmsAllowed: true,
      birthdaySmsAllowed: false,
      version: 2,
    });

    const result = mergeCommunicationPreferences(
      baseline,
      draft,
      latest,
      new Set<PreferenceKey>(['transactionalSmsAllowed']),
    );

    // O servidor alterou outro campo; o campo editado ficou igual ao baseline,
    // por isso não há conflito e a escolha local prevalece.
    expect(result.conflicts).toEqual([]);
    expect(result.merged.transactionalSmsAllowed).toBe(false);
    expect(result.merged.birthdaySmsAllowed).toBe(false);
    expect(result.edited.has('transactionalSmsAllowed')).toBe(true);
  });

  it('mistura conflitos e edições resolvidas na mesma passagem', () => {
    const baseline = preferences();
    const draft = preferences({
      transactionalSmsAllowed: false,
      birthdaySmsAllowed: false,
      promotionalEmailConsent: true,
    });
    const latest = preferences({
      transactionalSmsAllowed: false,
      birthdaySmsAllowed: false,
      version: 3,
    });

    const result = mergeCommunicationPreferences(
      baseline,
      draft,
      latest,
      new Set<PreferenceKey>([
        'transactionalSmsAllowed',
        'birthdaySmsAllowed',
        'promotionalEmailConsent',
      ]),
    );

    expect(result.conflicts.map((field) => field.key)).toEqual([
      'transactionalSmsAllowed',
      'birthdaySmsAllowed',
    ]);
    expect(result.merged.transactionalSmsAllowed).toBe(false);
    expect(result.merged.birthdaySmsAllowed).toBe(false);
    expect(result.merged.promotionalEmailConsent).toBe(true);
    expect(result.edited.has('promotionalEmailConsent')).toBe(true);
    expect(result.edited.has('transactionalSmsAllowed')).toBe(false);
    expect(result.edited.has('birthdaySmsAllowed')).toBe(false);
  });

  it('não muta o conjunto de campos editados nem as entradas', () => {
    const baseline = preferences();
    const draft = preferences({ promotionalSmsConsent: true });
    const latest = preferences({ version: 2 });
    const edited = new Set<PreferenceKey>(['promotionalSmsConsent']);

    const result = mergeCommunicationPreferences(baseline, draft, latest, edited);

    expect(edited.has('promotionalSmsConsent')).toBe(true);
    expect(result.edited).not.toBe(edited);
    expect(baseline.version).toBe(1);
    expect(draft.version).toBe(1);
    expect(latest.version).toBe(2);
  });

  it('ignora metadados fora dos campos de preferência', () => {
    const baseline = preferences({ updatedBy: 'a', version: 1 });
    const draft = preferences({ updatedBy: 'b', version: 1 });
    const latest = preferences({
      updatedBy: 'server',
      updatedAt: '2026-02-01T00:00:00Z',
      version: 5,
    });

    const result = mergeCommunicationPreferences(baseline, draft, latest, new Set());

    expect(result.merged).toEqual(latest);
    expect(result.conflicts).toEqual([]);
  });
});
