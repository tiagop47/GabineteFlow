import { computePageQuality, PageQualityInput, QualityItem } from './page-quality';

function baseInput(overrides: Partial<PageQualityInput> = {}): PageQualityInput {
  return {
    tagline: 'Fisioterapia e reabilitação no centro de Lisboa',
    addressLine: 'Avenida da Liberdade, 120',
    postalCode: '1250-146',
    city: 'Lisboa',
    phone: '+351 210 000 000',
    email: '',
    openingHours: 'Segunda a sexta: 09:00–19:00',
    privacyNotice: 'Responsável: Clínica de teste.',
    showContacts: true,
    showTeam: true,
    services: [
      { id: 's1', name: 'Marcação', description: 'Avaliação inicial.' },
      { id: 's2', name: 'Seguimento', description: null },
    ],
    selectedServiceIds: new Set(['s1', 's2']),
    highlights: ['Estacionamento'],
    coverPresent: true,
    equipment: [{ id: 'e1', name: 'Laser', hasPhoto: true, hasDescription: true }],
    team: [{ id: 'p1', name: 'Ana', hasPhoto: true }],
    ...overrides,
  };
}

function item(result: ReturnType<typeof computePageQuality>, id: string): QualityItem {
  return result.items.find((entry) => entry.id === id)!;
}

describe('Qualidade da página pública', () => {
  it('considera a página pronta quando todos os pontos essenciais estão OK', () => {
    const result = computePageQuality(baseInput());
    expect(result.ready).toBe(true);
    expect(result.essentialDone).toBe(result.essentialTotal);
    expect(result.missingEssential).toHaveLength(0);
  });

  it('conta só itens essenciais aplicáveis no marcador', () => {
    // Contacts hidden: address, contact and hours drop out of the essentials score.
    const result = computePageQuality(baseInput({ showContacts: false }));
    const contactItems = result.items.filter((entry) =>
      ['address', 'contact', 'hours'].includes(entry.id),
    );
    expect(contactItems.every((entry) => !entry.applies)).toBe(true);
    expect(result.essentialTotal).toBe(5); // cover, tagline, privacy, services, equipment
    expect(result.ready).toBe(true);
  });

  it('exige a frase de apresentação entre 20 e 120 caracteres', () => {
    const short = computePageQuality(baseInput({ tagline: 'Curta' }));
    expect(item(short, 'tagline').state).toBe('missing');
    expect(item(short, 'tagline').detail).toContain('20');

    const empty = computePageQuality(baseInput({ tagline: '   ' }));
    expect(item(empty, 'tagline').state).toBe('missing');

    const ok = computePageQuality(baseInput({ tagline: 'a'.repeat(120) }));
    expect(item(ok, 'tagline').state).toBe('ok');

    const tooLong = computePageQuality(baseInput({ tagline: 'a'.repeat(121) }));
    expect(item(tooLong, 'tagline').state).toBe('missing');
    expect(item(tooLong, 'tagline').detail).toContain('121');
  });

  it('pede morada completa e contacto alternativo', () => {
    const result = computePageQuality(
      baseInput({ addressLine: '', postalCode: '', city: '', phone: '', email: '' }),
    );
    expect(item(result, 'address').state).toBe('missing');
    expect(item(result, 'address').detail).toContain('morada');
    expect(item(result, 'contact').state).toBe('missing');

    const emailOnly = computePageQuality(baseInput({ phone: '', email: 'a@b.pt' }));
    expect(item(emailOnly, 'contact').state).toBe('ok');

    const partialAddress = computePageQuality(baseInput({ postalCode: '', city: '' }));
    expect(item(partialAddress, 'address').detail).toContain('código postal');
    expect(item(partialAddress, 'address').detail).toContain('localidade');
  });

  it('exige horário de funcionamento e aviso de privacidade', () => {
    const result = computePageQuality(baseInput({ openingHours: ' ', privacyNotice: '' }));
    expect(item(result, 'hours').state).toBe('missing');
    expect(item(result, 'privacy').state).toBe('missing');
    expect(item(result, 'privacy').fix?.tab).toBe('marcacao');
  });

  it('avalia serviços online com descrição e assinala os que não têm', () => {
    const none = computePageQuality(baseInput({ selectedServiceIds: new Set() }));
    expect(item(none, 'services').state).toBe('missing');
    expect(item(none, 'services').fix?.tab).toBe('servicos-equipa');

    const undescribed = computePageQuality(
      baseInput({
        services: [
          { id: 's1', name: 'Marcação', description: 'Avaliação.' },
          { id: 's2', name: 'Seguimento', description: null },
        ],
        selectedServiceIds: new Set(['s1', 's2']),
      }),
    );
    const services = item(undescribed, 'services');
    expect(services.state).toBe('attention');
    expect(services.detail).toContain('Seguimento');
    expect(services.fix?.href).toBe('/configuracao');
    // Pelo menos um serviço descrito chega: o item recomendado não bloqueia a prontidão.
    expect(undescribed.ready).toBe(true);

    const allBare = computePageQuality(
      baseInput({
        services: [{ id: 's1', name: 'Marcação', description: null }],
        selectedServiceIds: new Set(['s1']),
      }),
    );
    expect(item(allBare, 'services').state).toBe('missing');

    const allDescribed = computePageQuality(
      baseInput({
        services: [{ id: 's1', name: 'Marcação', description: 'Avaliação.' }],
        selectedServiceIds: new Set(['s1']),
      }),
    );
    expect(item(allDescribed, 'services').state).toBe('ok');
    expect(item(allDescribed, 'services').fix?.href).toBe('/configuracao');
  });

  it('verifica fotografia e descrição dos equipamentos publicados', () => {
    const partial = computePageQuality(
      baseInput({
        equipment: [
          { id: 'e1', name: 'Laser', hasPhoto: true, hasDescription: true },
          { id: 'e2', name: 'Vapor', hasPhoto: false, hasDescription: true },
        ],
      }),
    );
    const equipment = item(partial, 'equipment');
    expect(equipment.state).toBe('attention');
    expect(equipment.detail).toContain('Vapor');
    expect(equipment.fix?.href).toBe('/equipamentos');

    const bare = computePageQuality(
      baseInput({
        equipment: [{ id: 'e1', name: 'Laser', hasPhoto: false, hasDescription: false }],
      }),
    );
    expect(item(bare, 'equipment').state).toBe('missing');
    expect(bare.ready).toBe(false);
    expect(bare.missingEssential.map((entry) => entry.id)).toContain('equipment');

    const none = computePageQuality(baseInput({ equipment: [] }));
    expect(item(none, 'equipment').applies).toBe(false);
    expect(item(none, 'equipment').state).toBe('ok');

    const loading = computePageQuality(baseInput({ equipment: 'loading' }));
    expect(item(loading, 'equipment').state).toBe('attention');
    expect(item(loading, 'equipment').pending).toBe(true);
    expect(item(loading, 'equipment').detail).toContain('A verificar');
    // Enquanto carrega, o ponto essencial não conta como concluído nem como em falta.
    expect(loading.essentialDone).toBe(loading.essentialTotal - 1);
    expect(loading.missingEssential).toHaveLength(0);

    const errored = computePageQuality(baseInput({ equipment: 'error' }));
    expect(item(errored, 'equipment').state).toBe('error');
    expect(item(errored, 'equipment').retry).toBe('equipment');
    expect(errored.ready).toBe(false);
    expect(errored.essentialDone).toBe(errored.essentialTotal - 1);
  });

  it('trata fotografia da equipa como recomendação e respeita a secção visível', () => {
    const missing = computePageQuality(
      baseInput({
        team: [
          { id: 'p1', name: 'Ana', hasPhoto: true },
          { id: 'p2', name: 'Bruno', hasPhoto: false },
        ],
      }),
    );
    const team = item(missing, 'team');
    expect(team.essential).toBe(false);
    expect(team.state).toBe('attention');
    expect(team.detail).toContain('Bruno');

    const hidden = computePageQuality(baseInput({ showTeam: false }));
    expect(item(hidden, 'team').applies).toBe(false);

    const emptyTeam = computePageQuality(baseInput({ showTeam: true, team: [] }));
    expect(item(emptyTeam, 'team').applies).toBe(false);
    expect(item(emptyTeam, 'team').state).toBe('ok');
    expect(item(emptyTeam, 'team').detail).toContain('Sem profissionais publicados');

    const loading = computePageQuality(baseInput({ team: 'loading' }));
    expect(item(loading, 'team').state).toBe('attention');
    expect(item(loading, 'team').pending).toBe(true);

    const errored = computePageQuality(baseInput({ team: 'error' }));
    expect(item(errored, 'team').state).toBe('error');
    expect(item(errored, 'team').retry).toBe('team');
  });

  it('recomenda destaques e nunca ultrapassa a contagem essencial', () => {
    const empty = computePageQuality(baseInput({ highlights: [] }));
    expect(item(empty, 'highlights').state).toBe('attention');
    expect(item(empty, 'highlights').essential).toBe(false);

    const result = computePageQuality(baseInput({ highlights: ['a', 'b', 'c'] }));
    expect(item(result, 'highlights').state).toBe('ok');
    expect(result.ready).toBe(true);
  });

  it('ordena os itens: em falta, recomendado, OK e «não se aplica» no fim', () => {
    const result = computePageQuality(
      baseInput({
        tagline: 'Curta', // missing
        openingHours: '', // missing
        highlights: [], // attention
        team: [{ id: 'p1', name: 'Ana', hasPhoto: false }], // attention
        equipment: [], // não se aplica
      }),
    );
    const groups = result.items.map((entry) =>
      !entry.applies ? 'na' : entry.state === 'missing' ? 'missing' : entry.state,
    );
    const rank = { error: 0, missing: 1, attention: 2, ok: 3, na: 4 } as const;
    const sorted = [...groups].sort((a, b) => rank[a] - rank[b]);
    expect(groups).toEqual(sorted);
    expect(groups[0]).toBe('missing');
    expect(groups.at(-1)).toBe('na');
    // A ordem dentro de cada grupo segue a ordem original dos itens.
    expect(result.items.map((entry) => entry.id).slice(0, 2)).toEqual(['tagline', 'hours']);
  });

  it('sinaliza a capa em falta e a verificação pendente', () => {
    const missing = computePageQuality(baseInput({ coverPresent: false }));
    expect(item(missing, 'cover').state).toBe('missing');
    expect(item(missing, 'cover').fix?.anchor).toBe('quality-cover');
    expect(missing.ready).toBe(false);

    const loading = computePageQuality(baseInput({ coverPresent: null }));
    expect(item(loading, 'cover').state).toBe('attention');
    expect(item(loading, 'cover').pending).toBe(true);
    expect(loading.ready).toBe(false);
  });
});
