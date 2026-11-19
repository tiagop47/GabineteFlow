import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Meta, Title } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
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
    intro: 'Marque a sua consulta de forma simples.',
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
        description: 'Primeira consulta de avaliação.',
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
    fixture.detectChanges();
    expect(root().querySelectorAll('gf-skeleton').length).toBe(0);
  });

  it('apresenta secções preenchidas, CTAs corretos, texto simples, mapa e não clobbera título ao sair', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
    fixture.detectChanges();

    expect(title.getTitle()).toBe('Gabinete Exemplo · Fisioterapia e bem-estar clínico');
    expect(meta.getTag('name="description"')?.getAttribute('content')).toBe(
      'Fisioterapia e bem-estar clínico',
    );

    // Strictly one primary button in the hero, labelled "Marcar consulta", without duplicate hero "Área de cliente".
    const primaries = Array.from(root().querySelectorAll<HTMLElement>('[gfButton]')).filter((el) =>
      el.classList.contains('bg-brand-700'),
    );
    expect(primaries).toHaveLength(1);
    expect(primaries[0].textContent?.trim()).toContain('Marcar consulta');
    expect(primaries[0].getAttribute('href')).toBe('/marcar/gabinete-exemplo');

    const hero = root().querySelector('section[aria-labelledby="home-hero-title"]')!;
    expect(hero.querySelector('aside')?.textContent).toContain('Rua Exemplo, 42, 1100-000 Lisboa');
    expect(hero.querySelector('a[href="/marcar/gabinete-exemplo/conta"]')).toBeNull();

    // Header + footer client area links remain available.
    const portalLinks = Array.from(root().querySelectorAll<HTMLAnchorElement>('a')).filter(
      (a) => a.getAttribute('href') === '/marcar/gabinete-exemplo/conta',
    );
    expect(portalLinks).toHaveLength(2);

    // Section copy uses "Sobre nós" and never exposes raw IANA "Europe/Lisbon".
    expect(root().querySelector('#home-about-title')?.textContent?.trim()).toBe('Sobre nós');
    expect(root().textContent).not.toContain('Europe/Lisbon');

    // Service deep-links and category grouping (never showing prices).
    expect(root().textContent).toContain('Fisioterapia');
    expect(root().textContent).toContain('Outros serviços');
    expect(root().textContent).not.toContain('€');
    const serviceLink = root().querySelector<HTMLAnchorElement>(
      'a[href="/marcar/gabinete-exemplo?servico=svc-1"]',
    );
    expect(serviceLink?.textContent).toContain('Marcar este serviço');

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
    expect(practitionerLink?.textContent).toContain('Marcar com Ana Silva');

    img?.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(root().querySelector('#equipa img')).toBeNull();
    expect(root().querySelector('#equipa')?.textContent).toContain('AS');

    // Equipment and OpenStreetMap link with concise visible label + accessible name.
    expect(root().querySelector('#equipamentos')?.textContent).toContain('Ondas de Choque');
    const mapLink = root().querySelector<HTMLAnchorElement>(
      'a[href^="https://www.openstreetmap.org/search?query="]',
    );
    expect(mapLink).not.toBeNull();
    expect(mapLink?.textContent?.trim()).toBe('Ver no mapa');
    expect(mapLink?.getAttribute('aria-label')).toContain('OpenStreetMap');
    expect(mapLink?.getAttribute('target')).toBe('_blank');
    expect(mapLink?.getAttribute('rel')).toBe('noopener noreferrer');
    expect(mapLink?.getAttribute('href')).toContain(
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
    fixture.detectChanges();

    const contacts = root().querySelector<HTMLElement>('#contactos')!;
    const focus = vi.spyOn(contacts, 'focus');
    root().querySelector<HTMLAnchorElement>('a[href$="#contactos"]')!.click();
    expect(contacts.tabIndex).toBe(-1);
    expect(focus).toHaveBeenCalledWith({ preventScroll: true });
    const service = root().querySelector<HTMLAnchorElement>('a[href$="?servico=svc-3"]')!;
    expect(service.closest('article')?.parentElement?.classList.contains('md:grid-cols-2')).toBe(
      false,
    );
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

    expect(root().querySelector('[role="alert"]')?.textContent).toContain('indisponível');
    const retry = Array.from(root().querySelectorAll('button')).find((b) =>
      b.textContent?.includes('Tentar novamente'),
    )!;
    retry.click();
    fixture.detectChanges();

    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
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
    fixture.detectChanges();

    expect(root().querySelector('#sobre')).toBeNull();
    expect(root().querySelector('#servicos')).toBeNull();
    expect(root().querySelector('#equipa')).toBeNull();
    expect(root().querySelector('#equipamentos')).toBeNull();
    expect(root().querySelector('#contactos')).toBeNull();
  });

  it('esconde ações de marcação (incluindo equipa) quando bookingAvailable é false e mantém contactos', () => {
    fixture.detectChanges();
    http
      .expectOne('/api/public/booking/gabinete-exemplo/home')
      .flush({ ...fullHome, bookingAvailable: false });
    fixture.detectChanges();

    expect(root().textContent).toContain('A marcação online está temporariamente indisponível');
    expect(root().querySelector('a[href="/marcar/gabinete-exemplo"]')).toBeNull();
    expect(root().querySelector('a[href*="?servico="]')).toBeNull();
    expect(root().querySelector('a[href*="?profissional="]')).toBeNull();
    expect(root().querySelector('#contactos')?.textContent).toContain('+351 210 000 000');
    expect(root().querySelector('a[href="/marcar/gabinete-exemplo/conta"]')).not.toBeNull();
  });

  it('não cria tel: sem algarismos nem mailto: com caracteres de query e mostra Ver contactos sem horários', () => {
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
    fixture.detectChanges();

    expect(root().querySelector('a[href^="tel:"]')).toBeNull();
    expect(root().querySelector('a[href^="mailto:"]')).toBeNull();
    expect(root().textContent).toContain('---');
    expect(root().textContent).toContain('teste@exemplo.pt?subject=injetado');
    expect(root().textContent).toContain('Ver contactos');
    expect(root().textContent).not.toContain('Atlantic/Azores');
    expect(root().textContent).toContain('Horas dos Açores');
  });

  it('reutiliza gf-booking-privacy, cancela pedidos de privacidade ao mudar slug e permite tentar novamente após erro', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/booking/gabinete-exemplo/home').flush(fullHome);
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
    fixture.detectChanges();

    expect(root().querySelector('h1')?.textContent).toContain('Outro Gabinete');
  });
});
