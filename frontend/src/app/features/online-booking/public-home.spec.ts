import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Meta, Title } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { PublicCrashState } from '../../core/public-error-handler';
import { PublicHomePage } from './online-booking-api';
import { PublicHome } from './public-home';

describe('Página pública (/g/:slug)', () => {
  let fixture: ComponentFixture<PublicHome>;
  let http: HttpTestingController;
  let title: Title;
  let meta: Meta;

  const fullHome: PublicHomePage = {
    clinicName: 'Gabinete Exemplo',
    slug: 'gabinete-exemplo',
    timeZone: 'Europe/Lisbon',
    tagline: 'Fisioterapia e bem-estar clínico',
    about: 'Linha 1 com <script>alert(1)</script>\nLinha 2 de apresentação.',
    intro: 'Faça a sua marcação de forma simples.',
    contacts: {
      addressLine: 'Rua Exemplo, 42',
      postalCode: '1100-000',
      city: 'Lisboa',
      phone: '+351 210 000 000',
      email: 'exemplo@exemplo.pt',
      openingHours: 'Segunda a sexta: 09:00–19:00\nSábado: 09:00–13:00',
    },
    highlights: ['Equipa certificada', 'Acesso facilitado'],
    services: [
      {
        id: 'svc-1',
        name: 'Avaliação inicial',
        durationMinutes: 45,
        description: 'Primeira marcação de avaliação.',
        category: 'Fisioterapia',
      },
      {
        id: 'svc-2',
        name: 'Sessão de acompanhamento',
        durationMinutes: 30,
        description: null,
        category: 'Fisioterapia',
      },
      {
        id: 'svc-3',
        name: 'Drenagem linfática',
        durationMinutes: 60,
        description: 'Sessão manual especializada.',
        category: null,
      },
    ],
    team: [
      {
        id: 'p-1',
        name: 'Ana Silva',
        imageUrl: '/api/public/booking/gabinete-exemplo/images/p-1',
      },
      {
        id: 'p-2',
        name: 'Rui Costa',
        imageUrl: null,
      },
    ],
    equipment: [
      {
        id: 'eq-1',
        name: 'Ondas de Choque',
        description: 'Equipamento clínico de reabilitação.',
      },
    ],
    bookingAvailable: true,
  };

  const root = () => fixture.nativeElement as HTMLElement;
  const flushAnonymousPortal = (slug = 'gabinete-exemplo', status = 401) => {
    http
      .expectOne(`/api/patient-portal/session/${slug}/requests?page=1`)
      .flush(null, { status, statusText: status === 401 ? 'Unauthorized' : 'Not Found' });
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [PublicHome],
      providers: [
        provideRouter([{ path: 'g/:slug', component: PublicHome }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    title = TestBed.inject(Title);
    meta = TestBed.inject(Meta);
    title.setTitle('GabineteFlow');
    meta.removeTag('name="description"');
    fixture = TestBed.createComponent(PublicHome);
    fixture.componentRef.setInput('slug', 'gabinete-exemplo');
  });

  afterEach(() => {
    // The machine estimate is a background read covered by its own test.
    http.match((request) => request.url.endsWith('/equipment-availability'));
    http.verify();
    fixture.destroy();
  });

  it('mostra esqueleto de carregamento enquanto aguarda a API', () => {
    fixture.detectChanges();
    expect(root().querySelector('.sr-only[role="status"]')?.textContent).toContain(
      'A carregar página.',
    );
    expect(root().querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();
    expect(root().querySelectorAll('gf-skeleton').length).toBe(0);
  });

  it('mostra a capa acima do título, alarga o Hero e recupera de uma imagem indisponível', () => {
    const sparseHome: PublicHomePage = {
      ...fullHome,
      about: null,
      contacts: null,
      highlights: [],
      services: [],
      equipment: [],
      coverImageUrl: '/api/public/booking/gabinete-exemplo/cover',
    };
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(sparseHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const hero = root().querySelector('.public-home-hero')!;
    const cover = hero.querySelector('img')!;
    expect(cover.getAttribute('src')).toBe(sparseHome.coverImageUrl);
    expect(cover.getAttribute('alt')).toBe('');
    expect(cover.compareDocumentPosition(hero.querySelector('h1')!)).toBe(
      Node.DOCUMENT_POSITION_FOLLOWING,
    );
    expect(root().querySelector('main')?.classList.contains('max-w-5xl')).toBe(true);

    cover.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(hero.querySelector('img')).toBeNull();
    expect(hero.querySelector('h1')?.textContent).toContain(fullHome.clinicName);
    expect(root().querySelector('main')?.classList.contains('max-w-3xl')).toBe(true);

    fixture.componentRef.setInput('slug', 'outro-gabinete');
    fixture.detectChanges();
    const nextCover = '/api/public/booking/outro-gabinete/cover';
    http.expectOne('/api/public/booking/outro-gabinete/home').flush({
      ...sparseHome,
      slug: 'outro-gabinete',
      coverImageUrl: nextCover,
    });
    flushAnonymousPortal('outro-gabinete');
    fixture.detectChanges();
    expect(root().querySelector('.public-home-hero img')?.getAttribute('src')).toBe(nextCover);
  });

  it('usa a ilustração quando a capa aponta para outra origem', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      coverImageUrl: 'https://externo.invalid/api/public/booking/gabinete-exemplo/cover',
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().querySelector('.public-home-hero img')).toBeNull();
    expect(root().querySelector('.public-home-hero svg')).not.toBeNull();
  });

  it('apresenta o monograma do estabelecimento quando não há capa', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const fallback = root().querySelector<HTMLElement>('.public-home-hero .aspect-video');
    expect(fallback?.getAttribute('aria-hidden')).toBe('true');
    expect(fallback?.textContent).toContain('GE');
  });

  it('divide o hero em grelha editorial com a capa, usa ilustração neutra em falha e mantém ordem das secções', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      coverImageUrl: '/api/public/booking/gabinete-exemplo/cover',
      news: [
        {
          id: 'n-1',
          title: 'Manutenção anual',
          body: 'O espaço fecha no dia 25.',
          publishedAt: '2026-11-20T12:00:00Z',
        },
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const hero = root().querySelector('.public-home-hero')!;
    const grid = hero.querySelector('[class*="lg:grid-cols-12"]')!;
    expect(grid).not.toBeNull();
    expect(grid.querySelector('img')?.getAttribute('src')).toBe(
      '/api/public/booking/gabinete-exemplo/cover',
    );
    expect(grid.querySelector('#home-hero-title')).not.toBeNull();
    // Sem «Como funciona» nem «Acesso rápido» na página pública redesenhada.
    expect(root().querySelector('#home-steps-title')).toBeNull();
    expect(root().querySelector('#home-quick-access-title')).toBeNull();

    // Uma falha da capa mostra a ilustração neutra SVG em páginas não esparsas.
    grid.querySelector('img')!.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(hero.querySelector('img')).toBeNull();
    expect(hero.querySelector('svg[viewBox="0 0 640 480"]')).not.toBeNull();

    // Ordem fixa: Serviços -> Equipamentos -> Equipa -> Sobre -> Novidades -> Contactos.
    const servicos = root().querySelector('#servicos')!;
    const equipamentos = root().querySelector('#equipamentos')!;
    const equipa = root().querySelector('#equipa')!;
    const sobre = root().querySelector('#sobre')!;
    const novidades = root().querySelector('#novidades')!;
    const contactos = root().querySelector('#contactos')!;
    expect(
      servicos.compareDocumentPosition(equipamentos) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(
      equipamentos.compareDocumentPosition(equipa) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(equipa.compareDocumentPosition(sobre) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(
      sobre.compareDocumentPosition(novidades) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(
      novidades.compareDocumentPosition(contactos) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
  });

  it('apresenta secções preenchidas, CTAs corretos, texto simples, mapa e não clobbera título ao sair', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(title.getTitle()).toBe('Gabinete Exemplo · Fisioterapia e bem-estar clínico');
    expect(meta.getTag('name="description"')?.getAttribute('content')).toBe(
      'Fisioterapia e bem-estar clínico',
    );

    const header = root().querySelector('gf-public-header')!;
    const headerBooking = header.querySelector<HTMLAnchorElement>(
      'a[gfButton][href="/marcar/gabinete-exemplo"]',
    );
    expect(headerBooking?.textContent?.trim()).toBe('Marcar');
    expect(headerBooking?.classList.contains('bg-brand-700')).toBe(true);
    expect(headerBooking?.classList.contains('min-h-11')).toBe(true);

    const hero = root().querySelector('section[aria-labelledby="home-hero-title"]')!;
    const heroPrimaries = hero.querySelectorAll('a[gfButton].bg-brand-700');
    expect(heroPrimaries).toHaveLength(1);
    expect(heroPrimaries[0].getAttribute('href')).toBe('/marcar/gabinete-exemplo');
    expect(heroPrimaries[0].textContent?.trim()).toBe('Marcar');
    expect(hero.textContent).toContain('Marcação online disponível · Lisboa');
    expect(hero.querySelector('a[href="/g/gabinete-exemplo#servicos"]')?.textContent).toContain(
      'Ver serviços',
    );
    expect(hero.querySelector('ul')?.textContent).toContain('Rua Exemplo, 42, 1100-000 Lisboa');
    expect(hero.querySelector('ul')?.textContent).toContain('Segunda a sexta: 09:00–19:00');
    expect(hero.querySelector('a[href="/marcar/gabinete-exemplo/conta"]')).toBeNull();

    // Header + footer client area links remain available.
    const portalLinks = Array.from(root().querySelectorAll<HTMLAnchorElement>('a')).filter(
      (a) => a.getAttribute('href') === '/marcar/gabinete-exemplo/conta',
    );
    expect(portalLinks).toHaveLength(2);
    expect(header.querySelector('a[href$="/conta"]')?.getAttribute('aria-label')).toBe(
      'Área de cliente',
    );

    // Section copy uses "Sobre nós" and never exposes raw IANA "Europe/Lisbon".
    expect(root().querySelector('#home-about-title')?.textContent?.trim()).toBe('Sobre nós');
    expect(root().textContent).not.toContain('Europe/Lisbon');

    // Service deep-links and category grouping (never showing prices).
    expect(root().textContent).toContain('Fisioterapia');
    expect(root().textContent).toContain('Outros serviços');
    expect(root().textContent).not.toContain('€');
    const serviceLink = root().querySelector<HTMLAnchorElement>(
      '#servicos a[href="/marcar/gabinete-exemplo?servico=svc-1"]',
    );
    expect(serviceLink?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Marcar: Avaliação inicial');
    expect(root().querySelector('#servicos')?.textContent).toContain(
      'Pedido sujeito a confirmação.',
    );

    // Plain text rendering (never innerHTML).
    expect(root().querySelector('script')).toBeNull();
    expect(root().textContent).toContain('Linha 1 com <script>alert(1)</script>');

    // Team photo, initials fallback (no 16:9 empty boxes), and practitioner deep-link.
    const team = root().querySelector('#equipa')!;
    const img = team.querySelector<HTMLImageElement>('img');
    expect(img?.getAttribute('src')).toContain('/api/public/booking/gabinete-exemplo/images/p-1');
    expect(team.querySelector('.aspect-video')).toBeNull();
    expect(team.textContent).toContain('RC');
    const practitionerLink = team.querySelector<HTMLAnchorElement>(
      'a[href="/marcar/gabinete-exemplo?profissional=p-1"]',
    );
    expect(practitionerLink?.getAttribute('aria-label')).toBeNull();
    expect(practitionerLink?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Marcar com Ana (Ana Silva)',
    );

    img?.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(root().querySelector('#equipa img')).toBeNull();
    expect(root().querySelector('#equipa')?.textContent).toContain('AS');

    const equipmentLink = header.querySelector<HTMLAnchorElement>(
      'nav a[href="/g/gabinete-exemplo#equipamentos"]',
    );
    expect(equipmentLink?.textContent?.trim()).toBe('Equipamentos');
    expect(root().querySelector('#equipamentos')?.textContent).toContain('Ondas de Choque');
    const mapLink = root().querySelector<HTMLAnchorElement>('#contactos a[target="_blank"]');
    expect(mapLink).not.toBeNull();
    expect(mapLink?.getAttribute('aria-label')).toBeNull();
    expect(mapLink?.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Abrir direções (abre no Google Maps)',
    );
    expect(mapLink?.getAttribute('target')).toBe('_blank');
    expect(mapLink?.getAttribute('rel')).toBe('noopener noreferrer');
    expect(mapLink?.getAttribute('href')).toBe(
      'https://www.google.com/maps/dir/?api=1&destination=' +
        encodeURIComponent('Rua Exemplo, 42, 1100-000 Lisboa'),
    );

    // Next route sets title before destroy; destroying PublicHome must keep incoming title and clean meta only.
    title.setTitle('Marcação online · GabineteFlow');
    fixture.destroy();
    expect(meta.getTag('name="description"')).toBeNull();
    expect(title.getTitle()).toBe('Marcação online · GabineteFlow');
  });

  it('mantém /g/:slug nos links de fragmento e foca #main ao usar o skip link', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const fragmentLinks = Array.from(root().querySelectorAll<HTMLAnchorElement>('a[href*="#"]'));
    expect(fragmentLinks.length).toBeGreaterThanOrEqual(6);
    for (const link of fragmentLinks) {
      const href = link.getAttribute('href') ?? '';
      expect(href, link.textContent ?? '').toMatch(/^\/g\/gabinete-exemplo#[a-z]+$/);
    }

    const skip = root().querySelector<HTMLAnchorElement>('a.skip-link')!;
    expect(skip.getAttribute('href')).toBe('/g/gabinete-exemplo#main');
    const main = root().querySelector<HTMLElement>('#main')!;
    const focusSpy = vi.spyOn(main, 'focus');
    skip.click();
    expect(focusSpy).toHaveBeenCalledOnce();
  });

  it('foca a secção ao seguir um link e dá a largura disponível às categorias com um serviço', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const contacts = root().querySelector<HTMLElement>('#contactos')!;
    const focus = vi.spyOn(contacts, 'focus');
    root().querySelector<HTMLAnchorElement>('a[href$="#contactos"]')!.click();
    expect(contacts.tabIndex).toBe(-1);
    expect(focus).toHaveBeenCalledWith({ preventScroll: true });
    const service = root().querySelector<HTMLAnchorElement>('#servicos a[href$="?servico=svc-3"]')!;
    const loneGroup = service.closest('article')?.parentElement;
    expect(loneGroup?.classList.contains('md:grid-cols-2')).toBe(false);
    expect(loneGroup?.classList.contains('sm:grid-cols-2')).toBe(false);
    expect(loneGroup?.classList.contains('lg:grid-cols-3')).toBe(false);

    const paired = root().querySelector<HTMLAnchorElement>('#servicos a[href$="?servico=svc-1"]')!;
    expect(paired.closest('article')?.parentElement?.classList.contains('sm:grid-cols-2')).toBe(
      true,
    );
  });

  it('calcula o primeiro nome público ignorando títulos PT-PT', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const component = fixture.componentInstance as unknown as {
      publicFirstName: (name: string) => string;
    };
    expect(component.publicFirstName('Dr.ª Ana Silva')).toBe('Ana');
    expect(component.publicFirstName('Enf. Rui')).toBe('Rui');
    expect(component.publicFirstName('Enf.ª Sofia')).toBe('Sofia');
  });

  it('usa grelha de 3 colunas quando uma categoria tem 3 serviços', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      services: [
        { id: 's-1', name: 'S1', durationMinutes: 30, description: null, category: 'Fisioterapia' },
        { id: 's-2', name: 'S2', durationMinutes: 30, description: null, category: 'Fisioterapia' },
        { id: 's-3', name: 'S3', durationMinutes: 30, description: null, category: 'Fisioterapia' },
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const grid = root().querySelector('#servicos article')?.parentElement;
    expect(grid?.classList.contains('lg:grid-cols-3')).toBe(true);
  });

  it('usa 2 colunas (sem 3) com 4 serviços ou 4 membros da equipa', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      services: [
        { id: 's-1', name: 'S1', durationMinutes: 30, description: null, category: 'Fisioterapia' },
        { id: 's-2', name: 'S2', durationMinutes: 30, description: null, category: 'Fisioterapia' },
        { id: 's-3', name: 'S3', durationMinutes: 30, description: null, category: 'Fisioterapia' },
        { id: 's-4', name: 'S4', durationMinutes: 30, description: null, category: 'Fisioterapia' },
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const serviceGrid = root().querySelector('#servicos article')?.parentElement;
    expect(serviceGrid?.classList.contains('sm:grid-cols-2')).toBe(true);
    expect(serviceGrid?.classList.contains('lg:grid-cols-3')).toBe(false);
  });

  it('usa 2 colunas (sem 3) com 4 membros da equipa', () => {
    fixture.detectChanges();
    const fourTeam = Array.from({ length: 4 }, (_, i) => ({
      id: `p-${i + 1}`,
      name: `Pessoa ${i + 1}`,
      imageUrl: null,
    }));
    http
      .expectOne('/api/public/booking/gabinete-exemplo/home')
      .flush({ ...fullHome, team: fourTeam });
    flushAnonymousPortal();
    fixture.detectChanges();

    const teamGrid = root().querySelector('#equipa article')?.parentElement;
    expect(teamGrid?.classList.contains('sm:grid-cols-2')).toBe(true);
    expect(teamGrid?.classList.contains('lg:grid-cols-3')).toBe(false);
  });

  it('limita a largura da grelha a uma coluna para equipamento único', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const grid = root().querySelector('#equipamentos gf-public-equipment-card')?.parentElement;
    expect(grid?.classList.contains('max-w-4xl')).toBe(true);
    expect(grid?.classList.contains('grid-cols-1')).toBe(true);
    expect(grid?.classList.contains('md:grid-cols-2')).toBe(false);
  });

  it('mostra a fotografia e recupera com ilustração neutra após uma falha isolada de carregamento', () => {
    const equipment = [
      { ...fullHome.equipment[0], imageUrl: '/api/public/booking/gabinete-exemplo/equipment/eq-1' },
      {
        id: 'eq-2',
        name: 'Laser',
        description: null,
        imageUrl: '/api/public/booking/gabinete-exemplo/equipment/eq-2',
      },
    ];
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({ ...fullHome, equipment });
    flushAnonymousPortal();
    fixture.detectChanges();

    const [card, otherCard] = Array.from(root().querySelectorAll('#equipamentos article'));
    const image = card.querySelector('img')!;
    expect(image.getAttribute('src')).toBe(equipment[0].imageUrl);
    expect(image.parentElement?.classList.contains('aspect-video')).toBe(true);
    expect(image.getAttribute('loading')).toBe('lazy');
    expect(card.querySelector('[data-testid="equipment-placeholder"]')).toBeNull();

    image.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(card.querySelector('img')).toBeNull();
    expect(card.querySelector('[data-testid="equipment-placeholder"]')).not.toBeNull();
    expect(otherCard.querySelector('img')).not.toBeNull();

    fixture.componentRef.setInput('slug', 'outro-gabinete');
    fixture.detectChanges();
    http
      .expectOne('/api/public/booking/outro-gabinete/home')
      .flush({ ...fullHome, slug: 'outro-gabinete', equipment });
    flushAnonymousPortal('outro-gabinete');
    fixture.detectChanges();
    expect(root().querySelector('#equipamentos article img')).not.toBeNull();
  });

  it('limita a três as ligações de serviços associados e remete os restantes para a secção de serviços', () => {
    const services = Array.from({ length: 4 }, (_, index) => ({
      ...fullHome.services[0],
      id: `linked-${index}`,
      name: `Sessão ${index + 1}`,
      equipmentId: 'eq-1',
    }));
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      services: [
        { ...fullHome.services[0], equipmentId: 'eq-2' },
        fullHome.services[1],
        ...services,
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const card = root().querySelector('#equipamentos article')!;
    const links = Array.from(
      card.querySelectorAll(
        'a[href^="/marcar/"]:not([gfButton]):not([aria-label^="Ver disponibilidade"])',
      ),
    );
    expect(links.map((link) => link.getAttribute('href'))).toEqual(
      services.slice(0, 3).map((service) => `/marcar/gabinete-exemplo?servico=${service.id}`),
    );
    expect(links[0].textContent).toContain('Sessão 1 · 45 min');
    expect(card.querySelector('a[href="/g/gabinete-exemplo#servicos"]')?.textContent?.trim()).toBe(
      '+1 serviço',
    );
  });

  it('mostra a próxima vaga estimada por máquina e mantém a última leitura numa falha', () => {
    fixture.detectChanges();
    const equipment = [
      fullHome.equipment[0],
      { id: 'eq-2', name: 'Solário 2', description: null },
      { id: 'eq-3', name: 'Solário 3', description: null },
    ];
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      timeZone: 'Europe/Lisbon',
      equipment,
      services: [{ ...fullHome.services[0], equipmentId: 'eq-1' }],
    });
    flushAnonymousPortal();
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/equipment-availability').flush([
      {
        equipmentId: 'eq-1',
        name: 'Ondas de Choque',
        imageUrl: null,
        inMaintenance: false,
        nextFreeStartsAtUtc: '2026-11-07T15:25:00Z',
        serviceId: fullHome.services[0].id,
      },
      {
        equipmentId: 'eq-2',
        name: 'Solário 2',
        imageUrl: null,
        inMaintenance: false,
        nextFreeStartsAtUtc: null,
        serviceId: null,
      },
      {
        equipmentId: 'eq-3',
        name: 'Solário 3',
        imageUrl: null,
        inMaintenance: true,
        nextFreeStartsAtUtc: null,
        serviceId: null,
      },
    ]);
    fixture.detectChanges();

    const badges = Array.from(
      root().querySelectorAll('#equipamentos [data-testid="equipment-status-badge"]'),
    ).map((x) => x.textContent?.replace(/\s+/g, ' ').trim());
    expect(badges).toEqual(['Livre sábado às 15:25', 'Marcação na loja', 'Indisponível']);
    const cta = root().querySelector<HTMLAnchorElement>(
      '#equipamentos [data-testid="equipment-estimate"] a[href^="/marcar/"]',
    );
    expect(cta?.textContent?.trim()).toBe('Ver disponibilidade');
    expect(cta?.getAttribute('href')).toBe(
      `/marcar/gabinete-exemplo?servico=${fullHome.services[0].id}`,
    );
    const confirmationNotes = root().querySelectorAll(
      '#equipamentos [data-testid="equipment-confirmation-note"]',
    );
    expect(confirmationNotes).toHaveLength(1);
    expect(confirmationNotes[0].textContent?.trim()).toBe(
      'Horários estimados, sujeitos a confirmação.',
    );

    // A failed refresh (on focus) keeps the previous estimate.
    window.dispatchEvent(new Event('focus'));
    http
      .expectOne('/api/public/booking/gabinete-exemplo/equipment-availability')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    expect(root().querySelector('#equipamentos')?.textContent).toContain('Livre sábado às 15:25');
  });

  it.each([
    { inMaintenance: true, bookingAvailable: true },
    { inMaintenance: false, bookingAvailable: false },
  ])(
    'mostra serviços sem ligação quando a máquina ou a marcação está indisponível (%j)',
    ({ inMaintenance, bookingAvailable }) => {
      fixture.detectChanges();
      http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
        ...fullHome,
        equipment: [{ ...fullHome.equipment[0], inMaintenance }],
        services: [{ ...fullHome.services[0], equipmentId: 'eq-1' }],
        bookingAvailable,
      });
      flushAnonymousPortal();
      fixture.detectChanges();

      const card = root().querySelector('#equipamentos article')!;
      const badge = card.querySelector('[data-testid="equipment-status-badge"]');
      expect(badge?.textContent?.trim() ?? null).toBe(
        inMaintenance ? 'Indisponível' : 'Marcação na loja',
      );
      expect(card.textContent).toContain('Avaliação inicial · 45 min');
      expect(card.querySelector('a[href^="/marcar/"]')).toBeNull();
    },
  );

  it('em #contactos omite <dl>, mapa e grelha lg:grid-cols-12 quando só há horários', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      contacts: {
        addressLine: null,
        postalCode: null,
        city: null,
        phone: null,
        email: null,
        openingHours: 'Seg a Sex',
      },
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().querySelector('#contactos')).not.toBeNull();
    expect(root().querySelector('#contactos dl')).toBeNull();
    expect(root().querySelector('#contactos gf-public-map-card')).toBeNull();
    const grid = root().querySelector('#contactos > div');
    expect(grid?.classList.contains('lg:grid-cols-12')).toBe(false);
  });

  it('omite destaques de contactos no hero quando só há email', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      contacts: {
        addressLine: null,
        postalCode: null,
        city: null,
        phone: null,
        email: 'exemplo@exemplo.pt',
        openingHours: null,
      },
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const hero = root().querySelector('section[aria-labelledby="home-hero-title"]')!;
    expect(hero.querySelector('ul')).toBeNull();
  });

  it('mostra h1 no estado 404 quando a página não existe ou está desativada', () => {
    fixture.detectChanges();
    http
      .expectOne('/api/public/booking/gabinete-exemplo/home')
      .flush(null, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();

    expect(root().querySelector('h1')?.textContent?.trim()).toBe('Página não encontrada');
    expect(root().querySelector('a[href="/marcar/gabinete-exemplo"]')).toBeNull();
  });

  it('mostra erro em falha 5xx e permite tentar novamente', () => {
    fixture.detectChanges();
    http
      .expectOne('/api/public/booking/gabinete-exemplo/home')
      .flush(null, { status: 503, statusText: 'Service Unavailable' });
    fixture.detectChanges();

    expect(root().querySelector('h1')?.textContent?.trim()).toBe(
      'Não foi possível carregar a página',
    );
    const retry = Array.from(root().querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retry).toBeDefined();
    retry.click();
    fixture.detectChanges();

    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();
    expect(root().querySelector('h1')?.textContent).toContain('Gabinete Exemplo');
  });

  it('omite secções vazias ou ocultadas pelo servidor', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      clinicName: 'Gabinete Simples',
      slug: 'gabinete-exemplo',
      timeZone: 'Europe/Lisbon',
      tagline: null,
      about: null,
      intro: null,
      contacts: null,
      highlights: [],
      services: [],
      team: [],
      equipment: [],
      bookingAvailable: true,
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().querySelector('#novidades')).toBeNull();
    expect(root().querySelector('#sobre')).toBeNull();
    expect(root().querySelector('#servicos')).toBeNull();
    expect(root().querySelector('#equipa')).toBeNull();
    expect(root().querySelector('#equipamentos')).toBeNull();
    expect(root().querySelector('gf-public-header nav a[href$="#equipamentos"]')).toBeNull();
    expect(root().querySelector('#contactos')).toBeNull();
  });

  it('mostra o link discreto «Outros locais» quando há mais estabelecimentos publicados na instalação', () => {
    fixture.detectChanges();
    http
      .expectOne('/api/public/booking/gabinete-exemplo/home')
      .flush({ ...fullHome, hasOtherStores: true });
    flushAnonymousPortal();
    fixture.detectChanges();

    const link = root().querySelector<HTMLAnchorElement>('footer a[href="/lojas"]');
    expect(link?.textContent?.trim()).toBe('Outros locais');
  });

  it('omite «Outros locais» quando só existe uma loja publicada', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().querySelector('a[href="/lojas"]')).toBeNull();
  });

  it('mostra o link discreto «Área da equipa» para /entrar no rodapé', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const link = root().querySelector<HTMLAnchorElement>('footer a[href="/entrar"]');
    expect(link?.textContent?.trim()).toBe('Área da equipa');
  });

  it('esconde ações de marcação (incluindo equipa) quando bookingAvailable é false e mantém contactos', () => {
    fixture.detectChanges();
    http
      .expectOne('/api/public/booking/gabinete-exemplo/home')
      .flush({ ...fullHome, bookingAvailable: false });
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().textContent).toContain('A marcação online está temporariamente indisponível');
    expect(root().querySelector('a[href="/marcar/gabinete-exemplo"]')).toBeNull();
    expect(root().querySelector('a[href*="?servico="]')).toBeNull();
    expect(root().querySelector('a[href*="?profissional="]')).toBeNull();
    expect(root().querySelector('#contactos')?.textContent).toContain('+351 210 000 000');
    expect(root().querySelector('a[href="/marcar/gabinete-exemplo/conta"]')).not.toBeNull();
  });

  it('não cria tel: sem algarismos nem mailto: com caracteres de query e formata fuso amigável', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      timeZone: 'Atlantic/Azores',
      contacts: {
        addressLine: null,
        postalCode: null,
        city: 'Ponta Delgada',
        phone: '---',
        email: 'teste@exemplo.pt?subject=injetado',
        openingHours: null,
      },
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().querySelector('a[href^="tel:"]')).toBeNull();
    expect(root().querySelector('a[href^="mailto:"]')).toBeNull();
    expect(root().textContent).toContain('---');
    expect(root().textContent).toContain('teste@exemplo.pt?subject=injetado');
    expect(root().textContent).not.toContain('Atlantic/Azores');
    expect(root().textContent).toContain('Hora dos Açores');
  });

  it('reutiliza gf-booking-privacy, cancela pedidos de privacidade ao mudar slug e permite tentar novamente após erro', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const details = root().querySelector('gf-booking-privacy details') as HTMLDetailsElement;
    expect(details).not.toBeNull();
    expect(details.textContent).toContain('Ficheiros da aplicação');

    // Open privacy, then switch slug before response arrives -> old request must be cancelled.
    details.open = true;
    details.dispatchEvent(new Event('toggle'));
    fixture.detectChanges();
    const oldPrivacy = http.expectOne('/api/public/booking/gabinete-exemplo/privacy');

    fixture.componentRef.setInput('slug', 'outro-gabinete');
    fixture.detectChanges();
    expect(oldPrivacy.cancelled).toBe(true);

    http
      .expectOne('/api/public/booking/outro-gabinete/home')
      .flush({ ...fullHome, clinicName: 'Outro Gabinete', slug: 'outro-gabinete' });
    flushAnonymousPortal('outro-gabinete');
    fixture.detectChanges();

    // Open privacy on new slug, fail with 503, then retry and succeed.
    const nextDetails = root().querySelector('gf-booking-privacy details') as HTMLDetailsElement;
    nextDetails.open = true;
    nextDetails.dispatchEvent(new Event('toggle'));
    fixture.detectChanges();

    http
      .expectOne('/api/public/booking/outro-gabinete/privacy')
      .flush(null, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();

    const retryBtn = Array.from(nextDetails.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    expect(retryBtn).toBeDefined();
    retryBtn.click();
    fixture.detectChanges();

    http
      .expectOne('/api/public/booking/outro-gabinete/privacy')
      .flush({ privacyNotice: 'Aviso do outro <seguro>' });
    fixture.detectChanges();

    expect(nextDetails.textContent).toContain('Aviso do outro <seguro>');
    expect(nextDetails.querySelector('seguro')).toBeNull();
  });

  it('cancela pedidos anteriores de home quando o slug muda', () => {
    fixture.detectChanges();
    const first = http.expectOne('/api/public/booking/gabinete-exemplo/home');
    fixture.componentRef.setInput('slug', 'outro-gabinete');
    fixture.detectChanges();

    expect(first.cancelled).toBe(true);
    const second = http.expectOne('/api/public/booking/outro-gabinete/home');
    second.flush({ ...fullHome, clinicName: 'Outro Gabinete', slug: 'outro-gabinete' });
    flushAnonymousPortal('outro-gabinete');
    fixture.detectChanges();

    expect(root().querySelector('h1')?.textContent).toContain('Outro Gabinete');
  });

  it('apresenta novidades publicadas em texto simples e inclui ligação #novidades', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      news: [
        {
          id: 'n-2',
          title: 'Novo horário de inverno',
          body: 'Passamos a abrir às 08:30.\n<script>alert(2)</script>',
          publishedAt: '2026-11-20T12:00:00Z',
        },
        {
          id: 'n-1',
          title: 'Reabertura da sala 2',
          body: 'Já disponível para sessões de reabilitação.',
          publishedAt: '2026-11-18T09:00:00Z',
        },
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const newsSection = root().querySelector('#novidades')!;
    expect(newsSection).not.toBeNull();
    const titles = Array.from(newsSection.querySelectorAll('article h3')).map((h) =>
      h.textContent?.trim(),
    );
    expect(titles).toEqual(['Novo horário de inverno', 'Reabertura da sala 2']);
    expect(newsSection.querySelector('script')).toBeNull();
    expect(newsSection.textContent).toContain('<script>alert(2)</script>');
    expect(root().querySelector('a[href="/g/gabinete-exemplo#novidades"]')).not.toBeNull();
  });

  it('mostra estado de marcações em pausa e mantém novidades e pedidos históricos autenticados', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      bookingAvailable: false,
      bookingPaused: true,
      news: [
        {
          id: 'n-1',
          title: 'Manutenção anual',
          body: 'Voltamos a abrir novas marcações na próxima semana.',
          publishedAt: '2026-11-19T10:00:00Z',
        },
      ],
    });
    http.expectOne('/api/patient-portal/session/gabinete-exemplo/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      items: [
        {
          id: 'req-1',
          startsAt: '2026-11-10T10:00:00Z',
          serviceName: 'Avaliação inicial',
          practitionerName: 'Ana Silva',
          status: 'Completed',
        },
      ],
      hasMore: false,
    });
    fixture.detectChanges();

    expect(root().textContent).toContain('temporariamente em pausa');
    expect(root().querySelector('a[href="/marcar/gabinete-exemplo"]')).toBeNull();
    expect(root().querySelector('a[href*="?conta=1"]')).toBeNull();
    expect(root().querySelector('#novidades')?.textContent).toContain('Manutenção anual');

    const own = root().querySelector('section[aria-labelledby="home-own-requests-title"]')!;
    expect(own).not.toBeNull();
    expect(own.textContent).toContain('Avaliação inicial');
    expect(own.textContent).toContain('Ana Silva');
    expect(own.textContent).toContain('Concluído');
    expect(own.querySelector('a[href="/marcar/gabinete-exemplo/conta"]')).not.toBeNull();
  });

  it('emite resumo limitado dos próprios pedidos com sessão ativa e cancela pedidos pendentes ao mudar de slug', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    const firstPortal = http.expectOne(
      '/api/patient-portal/session/gabinete-exemplo/requests?page=1',
    );
    firstPortal.flush({
      timeZone: 'Europe/Lisbon',
      items: [
        {
          id: 'req-1',
          startsAt: '2099-05-10T09:00:00Z',
          serviceName: 'Fisioterapia respiratória',
          practitionerName: 'Ana Silva',
          status: 'Accepted',
        },
        {
          id: 'req-2',
          startsAt: '2099-05-12T11:00:00Z',
          serviceName: 'Drenagem linfática',
          practitionerName: 'Rui Costa',
          status: 'Pending',
        },
        {
          id: 'req-3',
          startsAt: '2025-01-10T10:00:00Z',
          serviceName: 'Marcação antiga 1',
          practitionerName: 'Ana Silva',
          status: 'Completed',
        },
        {
          id: 'req-4',
          startsAt: '2024-01-10T10:00:00Z',
          serviceName: 'Marcação antiga 2',
          practitionerName: 'Rui Costa',
          status: 'Completed',
        },
      ],
      hasMore: false,
    });
    fixture.detectChanges();

    const own = root().querySelector('section[aria-labelledby="home-own-requests-title"]')!;
    expect(own).not.toBeNull();
    expect(own.querySelectorAll('li')).toHaveLength(3);
    expect(own.textContent).toContain('Fisioterapia respiratória');
    expect(own.textContent).toContain('Ver todos os pedidos');
    expect(own.querySelector('a[href="/marcar/gabinete-exemplo?conta=1"]')).not.toBeNull();

    // Switch slug -> immediately clears private data and cancels in-flight portal requests on next navigation.
    fixture.componentRef.setInput('slug', 'outro-gabinete');
    fixture.detectChanges();
    expect(root().querySelector('section[aria-labelledby="home-own-requests-title"]')).toBeNull();

    http
      .expectOne('/api/public/booking/outro-gabinete/home')
      .flush({ ...fullHome, clinicName: 'Outro Gabinete', slug: 'outro-gabinete' });
    const pendingPortal = http.expectOne(
      '/api/patient-portal/session/outro-gabinete/requests?page=1',
    );
    fixture.componentRef.setInput('slug', 'terceiro-gabinete');
    fixture.detectChanges();
    expect(pendingPortal.cancelled).toBe(true);

    http
      .expectOne('/api/public/booking/terceiro-gabinete/home')
      .flush({ ...fullHome, clinicName: 'Terceiro Gabinete', slug: 'terceiro-gabinete' });
    flushAnonymousPortal('terceiro-gabinete', 404);
    fixture.detectChanges();
    expect(root().querySelector('section[aria-labelledby="home-own-requests-title"]')).toBeNull();
    expect(root().querySelector('[role="alert"]')).toBeNull();
  });

  it('limpa imediatamente o resumo em logout de outro separador e suprime resposta 200 atrasada em voo', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    const inFlightPortal = http.expectOne(
      '/api/patient-portal/session/gabinete-exemplo/requests?page=1',
    );

    // Cross-tab logout arrives while the portal requests GET is still in flight.
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({
          id: 'evt-logout-inflight',
          senderId: 'other-tab',
          type: 'logout',
        }),
      }),
    );
    fixture.detectChanges();

    expect(inFlightPortal.cancelled).toBe(true);
    expect(root().querySelector('section[aria-labelledby="home-own-requests-title"]')).toBeNull();
    expect(root().querySelector('h1')?.textContent).toContain('Gabinete Exemplo');

    // Now simulate a new session in another tab, load summary, then log out from another tab.
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({
          id: 'evt-changed-1',
          senderId: 'other-tab',
          type: 'changed',
          slug: 'gabinete-exemplo',
        }),
      }),
    );
    fixture.detectChanges();

    http.expectOne('/api/patient-portal/session/gabinete-exemplo/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      items: [
        {
          id: 'req-99',
          startsAt: '2099-06-01T10:00:00Z',
          serviceName: 'Avaliação inicial',
          practitionerName: 'Ana Silva',
          status: 'Accepted',
        },
      ],
      hasMore: false,
    });
    fixture.detectChanges();
    expect(
      root().querySelector('section[aria-labelledby="home-own-requests-title"]'),
    ).not.toBeNull();

    // Logout event from another tab immediately clears the visible summary without touching public content.
    window.dispatchEvent(
      new StorageEvent('storage', {
        key: 'gabineteflow.patient-portal-session-event',
        newValue: JSON.stringify({
          id: 'evt-logout-2',
          senderId: 'other-tab',
          type: 'logout',
        }),
      }),
    );
    fixture.detectChanges();
    expect(root().querySelector('section[aria-labelledby="home-own-requests-title"]')).toBeNull();
    expect(root().querySelector('h1')?.textContent).toContain('Gabinete Exemplo');
    expect(root().querySelector('[role="alert"]')).toBeNull();
  });

  it('no telemóvel oculta serviços além dos 3 primeiros até clicar «Ver todos»', () => {
    fixture.detectChanges();
    const services = Array.from({ length: 5 }, (_, i) => ({
      id: `s-${i + 1}`,
      name: `Serviço ${i + 1}`,
      durationMinutes: 30,
      description: null,
      category: null,
    }));
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({ ...fullHome, services });
    flushAnonymousPortal();
    fixture.detectChanges();

    const cards = Array.from(root().querySelectorAll('#servicos article'));
    expect(cards).toHaveLength(5);
    expect(cards.slice(0, 3).every((c) => !c.classList.contains('max-sm:hidden'))).toBe(true);
    expect(cards.slice(3).every((c) => c.classList.contains('max-sm:hidden'))).toBe(true);

    const showAllBtn = root().querySelector<HTMLButtonElement>('#servicos button')!;
    expect(showAllBtn.textContent?.trim()).toBe('Ver todos (5)');
    expect(showAllBtn.getAttribute('aria-expanded')).toBe('false');
    const controlled = root().querySelector('#' + showAllBtn.getAttribute('aria-controls'));
    expect(controlled?.querySelectorAll('article')).toHaveLength(5);
    showAllBtn.click();
    fixture.detectChanges();

    expect(showAllBtn.textContent?.trim()).toBe('Ver menos');
    expect(showAllBtn.getAttribute('aria-expanded')).toBe('true');
    expect(cards.every((c) => !c.classList.contains('max-sm:hidden'))).toBe(true);

    showAllBtn.click();
    fixture.detectChanges();
    expect(showAllBtn.getAttribute('aria-expanded')).toBe('false');
    expect(cards.slice(3).every((c) => c.classList.contains('max-sm:hidden'))).toBe(true);
  });

  it('coloca Equipamentos antes de Serviços quando há equipamentos publicados e até 2 serviços', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      services: fullHome.services.slice(0, 2),
      equipment: [fullHome.equipment[0], { ...fullHome.equipment[0], id: 'eq-2' }],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const servicos = root().querySelector('#servicos')!;
    const equipamentos = root().querySelector('#equipamentos')!;
    expect(
      equipamentos.compareDocumentPosition(servicos) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
  });

  it('mostra «Próxima vaga hoje às HH:mm» no Hero quando há disponibilidade de equipamentos', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();
    vi.useFakeTimers();
    try {
      vi.setSystemTime(new Date('2026-11-07T10:00:00Z'));
      http.expectOne('/api/public/booking/gabinete-exemplo/equipment-availability').flush([
        {
          equipmentId: 'eq-1',
          name: 'Ondas de Choque',
          imageUrl: null,
          inMaintenance: false,
          nextFreeStartsAtUtc: '2026-11-07T15:25:00Z',
          serviceId: fullHome.services[0].id,
        },
        {
          equipmentId: 'eq-2',
          name: 'Solário 2',
          imageUrl: null,
          inMaintenance: false,
          nextFreeStartsAtUtc: '2026-11-08T09:00:00Z',
          serviceId: fullHome.services[0].id,
        },
      ]);
      fixture.detectChanges();

      const hero = root().querySelector('section[aria-labelledby="home-hero-title"]')!;
      expect(hero.textContent).toContain('Próxima vaga hoje às 15:25');

      // When only tomorrow's slot is available, shows "amanhã às HH:MM"
      window.dispatchEvent(new Event('focus'));
      http.expectOne('/api/public/booking/gabinete-exemplo/equipment-availability').flush([
        {
          equipmentId: 'eq-2',
          name: 'Solário 2',
          imageUrl: null,
          inMaintenance: false,
          nextFreeStartsAtUtc: '2026-11-08T09:00:00Z',
          serviceId: fullHome.services[0].id,
        },
      ]);
      fixture.detectChanges();
      expect(hero.textContent).toContain('Próxima vaga amanhã às 09:00');
    } finally {
      vi.useRealTimers();
    }
  });

  it('usa linguagem neutra e sem eyebrows em maiúsculas nas secções redesenhadas', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      clinicName: 'Espaço Aurora',
      tagline: 'Marcações online simples',
      intro: null,
      about: 'Apresentação neutra.',
      services: [
        { id: 's-1', name: 'Sessão A', durationMinutes: 30, description: null, category: null },
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    for (const selector of [
      'gf-public-header',
      '.public-home-hero',
      '#servicos',
      '#equipa',
      '#sobre',
    ]) {
      const el = root().querySelector(selector)!;
      expect(el.querySelector('.uppercase')).toBeNull();
      expect(el.textContent).not.toMatch(/\bconsultas?\b/i);
      expect(el.textContent).not.toMatch(/\bespecialistas?\b/i);
      expect(el.textContent).not.toMatch(/\bgabinetes?\b/i);
    }
  });

  it('abre a localização no Google Maps com pré-visualização neutra sem iframe antes do clique e sem botão duplicado', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    expect(root().querySelector('#contactos iframe')).toBeNull();
    const mapCard = root().querySelector('#contactos gf-public-map-card');
    expect(mapCard?.textContent).toContain('Ver mapa');
    expect(mapCard?.textContent).toContain(
      'O mapa é fornecido pelo Google; ao abrir, aplicam-se as regras de privacidade do Google.',
    );
    const externalLinks = root().querySelectorAll<HTMLAnchorElement>(
      '#contactos a[target="_blank"]',
    );
    expect(externalLinks.length).toBe(1);
    const link = externalLinks[0];
    expect(link.textContent?.replace(/\s+/g, ' ').trim()).toBe(
      'Abrir direções (abre no Google Maps)',
    );
    expect(link.getAttribute('rel')).toBe('noopener noreferrer');
    const url = new URL(link.href);
    expect(url.origin).toBe('https://www.google.com');
    expect(url.searchParams.get('destination')).toBe('Rua Exemplo, 42, 1100-000 Lisboa');
  });

  it('mostra "desde X €" nos cartões de serviços apenas quando o servidor envia preço', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      services: [
        { ...fullHome.services[0], price: 35 },
        { ...fullHome.services[1], price: null },
      ],
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const priceBadges = Array.from(root().querySelectorAll('[data-testid="service-price"]'));
    expect(priceBadges).toHaveLength(1);
    expect(priceBadges[0].textContent?.replace(/\s+/g, ' ').trim()).toMatch(/^desde 35,00\s*€$/);
  });

  it('barra fixa no telemóvel mostra a próxima vaga mais cedo e botão Marcar', () => {
    const callbacks: IntersectionObserverCallback[] = [];
    const originalIo = globalThis.IntersectionObserver;
    class MockIntersectionObserver {
      constructor(cb: IntersectionObserverCallback) {
        callbacks.push(cb);
      }
      observe() {}
      disconnect() {}
      unobserve() {}
    }
    vi.stubGlobal('IntersectionObserver', MockIntersectionObserver);
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-11-26T10:00:00Z'));

    try {
      fixture.detectChanges();
      http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
      flushAnonymousPortal();
      fixture.detectChanges();
      http.expectOne('/api/public/booking/gabinete-exemplo/equipment-availability').flush([
        {
          equipmentId: 'e1',
          inMaintenance: false,
          nextFreeStartsAtUtc: '2026-11-26T16:10:00Z',
          serviceId: 's1',
        },
        {
          equipmentId: 'e2',
          inMaintenance: false,
          nextFreeStartsAtUtc: '2026-11-26T15:25:00Z',
          serviceId: 's2',
        },
      ]);
      fixture.detectChanges();

      callbacks.at(-1)?.(
        [
          {
            isIntersecting: false,
            boundingClientRect: { bottom: -10 } as DOMRectReadOnly,
          } as IntersectionObserverEntry,
        ],
        {} as IntersectionObserver,
      );
      fixture.detectChanges();

      const bar = root().querySelector('aside.sticky-cta-bar');
      expect(bar).not.toBeNull();
      expect(bar?.textContent).toContain('Próxima vaga hoje às 15:25');
      const cta = bar?.querySelector<HTMLAnchorElement>('a[href="/marcar/gabinete-exemplo"]');
      expect(cta?.textContent?.trim()).toBe('Marcar');
      expect(cta?.classList.contains('w-full')).toBe(false);
    } finally {
      vi.useRealTimers();
      vi.stubGlobal('IntersectionObserver', originalIo);
    }
  });

  it('barra fixa no telemóvel omite hora inventada quando não há vagas de equipamento', () => {
    const callbacks: IntersectionObserverCallback[] = [];
    const originalIo = globalThis.IntersectionObserver;
    class MockIntersectionObserver {
      constructor(cb: IntersectionObserverCallback) {
        callbacks.push(cb);
      }
      observe() {}
      disconnect() {}
      unobserve() {}
    }
    vi.stubGlobal('IntersectionObserver', MockIntersectionObserver);

    try {
      fixture.detectChanges();
      http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
        ...fullHome,
        equipment: [],
      });
      flushAnonymousPortal();
      fixture.detectChanges();

      callbacks.at(-1)?.(
        [
          {
            isIntersecting: false,
            boundingClientRect: { bottom: -10 } as DOMRectReadOnly,
          } as IntersectionObserverEntry,
        ],
        {} as IntersectionObserver,
      );
      fixture.detectChanges();

      const bar = root().querySelector('aside.sticky-cta-bar');
      expect(bar).not.toBeNull();
      expect(bar?.textContent).not.toContain('Próxima vaga');
      const cta = bar?.querySelector<HTMLAnchorElement>('a[href="/marcar/gabinete-exemplo"]');
      expect(cta?.textContent?.trim()).toBe('Marcar');
      expect(cta?.classList.contains('w-full')).toBe(true);
    } finally {
      vi.stubGlobal('IntersectionObserver', originalIo);
    }
  });

  it('pedido Proposed apresenta proposedStartsAt e alerta de novo horário', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    http.expectOne('/api/patient-portal/session/gabinete-exemplo/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      items: [
        {
          id: 'req-p',
          startsAt: '2099-05-10T09:00:00Z',
          proposedStartsAt: '2099-05-11T10:00:00Z',
          serviceName: 'Avaliação inicial',
          practitionerName: 'Ana Silva',
          status: 'Proposed',
        },
      ],
      hasMore: false,
    });
    fixture.detectChanges();

    const own = root().querySelector('section[aria-labelledby="home-own-requests-title"]')!;
    expect(own).not.toBeNull();
    expect(own.textContent).toContain('Tem um novo horário proposto');
    expect(
      root().querySelector('gf-public-header a[href$="/conta"]')?.getAttribute('aria-label'),
    ).toBe('Os meus pedidos');
    const time = own.querySelector('time')!;
    expect(time.getAttribute('datetime')).toBe('2099-05-11T10:00:00Z');
  });

  it('expira resumo, alerta e badge da proposta sem interação quando o prazo passa', async () => {
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
    vi.setSystemTime(new Date('2027-01-10T10:00:00Z'));
    try {
      fixture.detectChanges();
      http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
        ...fullHome,
        equipment: [],
      });
      http.expectOne('/api/patient-portal/session/gabinete-exemplo/requests?page=1').flush({
        timeZone: 'Europe/Lisbon',
        items: [
          {
            id: 'req-proposal',
            startsAt: '2027-01-09T10:00:00Z',
            proposedStartsAt: '2027-01-10T10:30:00Z',
            proposalExpiresAt: '2027-01-10T10:01:00Z',
            serviceName: 'Proposta a expirar',
            practitionerName: 'Ana Silva',
            status: 'Proposed',
          },
          {
            id: 'req-accepted',
            startsAt: '2027-01-10T11:00:00Z',
            serviceName: 'Consulta aceite',
            practitionerName: 'Rui Costa',
            status: 'Accepted',
          },
          {
            id: 'req-cancelled',
            startsAt: '2027-01-10T11:30:00Z',
            serviceName: 'Consulta cancelada',
            practitionerName: 'Ana Silva',
            status: 'Cancelled',
          },
        ],
        hasMore: false,
      });
      fixture.detectChanges();

      const own = root().querySelector('section[aria-labelledby="home-own-requests-title"]')!;
      const requestItems = () => Array.from(own.querySelectorAll('li'));
      const names = () =>
        requestItems().map((item) => item.querySelector('p')?.textContent?.trim());
      expect(names()).toEqual(['Proposta a expirar', 'Consulta aceite', 'Consulta cancelada']);
      expect(own.textContent).toContain('Tem um novo horário proposto');
      expect(requestItems()[0].querySelector('gf-badge')?.textContent?.trim()).toBe(
        'Novo horário proposto',
      );

      await vi.advanceTimersByTimeAsync(61_000);
      fixture.detectChanges();

      expect(names()).toEqual(['Consulta aceite', 'Consulta cancelada', 'Proposta a expirar']);
      expect(own.textContent).not.toContain('Tem um novo horário proposto');
      expect(requestItems()[2].querySelector('gf-badge')?.textContent?.trim()).toBe('Expirado');
    } finally {
      vi.useRealTimers();
    }
  });

  it('sessão autenticada com 0 pedidos não renderiza cartão vazio', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    http.expectOne('/api/patient-portal/session/gabinete-exemplo/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      items: [],
      hasMore: false,
    });
    fixture.detectChanges();
    expect(root().querySelector('section[aria-labelledby="home-own-requests-title"]')).toBeNull();
  });

  it('mostra fallback inesperado sem texto técnico quando ocorre um erro imprevisto', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    TestBed.inject(PublicCrashState).markCrashed();
    fixture.detectChanges();

    expect(root().querySelector('h1')?.textContent?.trim()).toBe('Ocorreu um erro inesperado');
    expect(root().textContent).toContain('Tentar novamente');
    expect(root().textContent).not.toContain('TypeError');
    expect(root().textContent).not.toContain('stack');
    expect(root().textContent).not.toContain('Exception');
  });

  it('proposta Proposed expirada mostra badge Expirado e não dispara alerta de novo horário', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    http.expectOne('/api/patient-portal/session/gabinete-exemplo/requests?page=1').flush({
      timeZone: 'Europe/Lisbon',
      items: [
        {
          id: 'req-expired',
          startsAt: '2099-05-10T09:00:00Z',
          proposedStartsAt: '2099-05-11T10:00:00Z',
          proposalExpiresAt: '2020-01-01T10:00:00Z',
          serviceName: 'Avaliação inicial',
          practitionerName: 'Ana Silva',
          status: 'Proposed',
        },
      ],
      hasMore: false,
    });
    fixture.detectChanges();

    const own = root().querySelector('section[aria-labelledby="home-own-requests-title"]')!;
    expect(own).not.toBeNull();
    expect(own.textContent).not.toContain('Tem um novo horário proposto');
    expect(own.textContent).toContain('Expirado');
  });

  it('apresenta openingHours multilinhas nos destaques do Hero separadas por " · "', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush({
      ...fullHome,
      contacts: {
        ...fullHome.contacts,
        openingHours: 'Seg–Sex: 09:00–18:00\nSáb: 09:00–13:00',
      },
    });
    flushAnonymousPortal();
    fixture.detectChanges();

    const heroHighlights = root().querySelector('section[aria-labelledby="home-hero-title"] ul')!;
    expect(heroHighlights).not.toBeNull();
    expect(heroHighlights.textContent).toContain('Seg–Sex: 09:00–18:00 · Sáb: 09:00–13:00');
    expect(root().querySelector('#contactos')?.textContent).toContain(
      'Seg–Sex: 09:00–18:00\nSáb: 09:00–13:00',
    );
  });

  it('shows header section navigation only from the lg breakpoint to avoid truncating the clinic name at 768 px', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    flushAnonymousPortal();
    fixture.detectChanges();

    const nav = root().querySelector<HTMLElement>('nav[aria-label="Secções da página"]')!;
    expect(nav).not.toBeNull();
    expect(nav.classList.contains('lg:flex')).toBe(true);
    expect(nav.classList.contains('md:flex')).toBe(false);
  });
});
