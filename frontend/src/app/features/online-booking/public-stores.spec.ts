import { ChangeDetectionStrategy, Component } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { PublicHomePage } from './online-booking-api';
import { PublicStores } from './public-stores';

@Component({ template: '', changeDetection: ChangeDetectionStrategy.OnPush })
class StorePageStub {}

describe('Página pública da empresa (/lojas)', () => {
  let fixture: ComponentFixture<PublicStores>;
  let http: HttpTestingController;
  const params = new BehaviorSubject(convertToParamMap({}));
  const zone = (slug: string, name: string): PublicHomePage => ({
    slug,
    clinicName: name,
    timeZone: 'Europe/Lisbon',
    tagline: null,
    about: null,
    intro: null,
    highlights: [],
    bookingAvailable: true,
    contacts: {
      addressLine: 'Rua de teste, 10',
      postalCode: '4000-000',
      city: 'Porto',
      phone: '+351 220 000 001',
      email: 'teste@example.invalid',
      openingHours: 'Segunda a sexta: 09:00–18:00',
    },
    services: [
      {
        id: 'service',
        name: `Serviço ${name}`,
        durationMinutes: 30,
        description: 'Descrição pública',
        category: null,
      },
    ],
    team: [{ id: 'person', name: `Profissional ${name}`, imageUrl: null }],
    equipment: [
      { id: 'equipment', name: `Equipamento ${name}`, description: 'Equipamento publicado' },
    ],
    news: [
      {
        id: 'news',
        title: `Novidade ${name}`,
        body: 'Texto publicado',
        publishedAt: slug === 'norte' ? '2026-11-01T12:00:00Z' : '2026-11-20T12:00:00Z',
      },
    ],
  });
  const zones = [zone('norte', 'Norte'), zone('sul', 'Sul')];
  const root = () => fixture.nativeElement as HTMLElement;
  const load = (items = zones) => {
    fixture.detectChanges();
    http.expectOne('/api/public/home').flush({ companyName: 'Empresa de teste', zones: items });
    fixture.detectChanges();
  };
  const chip = (text: string) =>
    Array.from(root().querySelectorAll<HTMLButtonElement>('[role="group"] button')).find(
      (button) => button.textContent?.trim() === text,
    )!;

  beforeEach(() => {
    params.next(convertToParamMap({}));
    TestBed.configureTestingModule({
      imports: [PublicStores],
      providers: [
        provideRouter([{ path: 'g/:slug', component: StorePageStub }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ActivatedRoute, useValue: { queryParamMap: params } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PublicStores);
  });
  afterEach(() => {
    http.verify();
    fixture.destroy();
  });

  it('agrega as secções públicas, contactos e ligações de marcação de todas as zonas', () => {
    fixture.detectChanges();
    expect(root().querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
    load();
    expect(TestBed.inject(Title).getTitle()).toBe('Empresa de teste · GabineteFlow');
    expect(root().querySelector('h1')?.textContent).toContain('Empresa de teste');
    expect(chip('Todas as zonas').getAttribute('aria-pressed')).toBe('true');
    for (const id of ['servicos', 'equipamentos', 'equipa', 'novidades', 'contactos']) {
      expect(
        root().querySelectorAll(`#${id} article, #${id} gf-public-equipment-card`).length,
      ).toBeGreaterThanOrEqual(2);
    }
    expect(root().querySelectorAll('#servicos gf-badge')).toHaveLength(2);
    expect(root().querySelector('a[href="/marcar/norte?servico=service"]')).not.toBeNull();
    expect(root().querySelector('a[href="/marcar/sul?profissional=person"]')).not.toBeNull();
    expect(root().querySelector('a[href="/g/norte"]')).not.toBeNull();
    expect(root().querySelector('a[href^="tel:"]')).not.toBeNull();
    expect(root().querySelector('a[href="mailto:teste@example.invalid"]')).not.toBeNull();
    expect(root().querySelector('#contactos')?.textContent).toContain('09:00–18:00');
    const news = root().querySelectorAll('#novidades h3');
    expect(Array.from(news).map((item) => item.textContent?.trim())).toEqual([
      'Novidade Sul',
      'Novidade Norte',
    ]);
  });

  it('sincroniza o chip Zona com a URL sem recarregar os dados', async () => {
    load();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    chip('Sul').click();
    expect(navigate).toHaveBeenCalledWith(
      [],
      expect.objectContaining({ queryParams: { zona: 'sul' }, queryParamsHandling: 'merge' }),
    );
    params.next(convertToParamMap({ zona: 'sul' }));
    fixture.detectChanges();
    expect(chip('Sul').getAttribute('aria-pressed')).toBe('true');
    for (const id of ['servicos', 'equipamentos', 'equipa', 'novidades', 'contactos']) {
      expect(root().querySelector(`#${id}`)?.textContent).toContain('Sul');
      expect(root().querySelector(`#${id}`)?.textContent).not.toContain('Norte');
    }
    expect(root().querySelectorAll('#servicos gf-badge')).toHaveLength(0);
    chip('Todas as zonas').click();
    expect(navigate).toHaveBeenLastCalledWith(
      [],
      expect.objectContaining({ queryParams: { zona: null } }),
    );
    params.next(convertToParamMap({}));
    fixture.detectChanges();
    expect(root().querySelectorAll('#servicos article')).toHaveLength(2);
  });

  it('aplica ?zona= inicial e acompanha voltar/avançar; zona desconhecida mostra todas', () => {
    params.next(convertToParamMap({ zona: 'norte' }));
    load();
    expect(root().querySelectorAll('#servicos article')).toHaveLength(1);
    expect(root().querySelector('#servicos')?.textContent).toContain('Norte');
    params.next(convertToParamMap({ zona: 'inexistente' }));
    fixture.detectChanges();
    expect(chip('Todas as zonas').getAttribute('aria-pressed')).toBe('true');
    expect(root().querySelectorAll('#servicos article')).toHaveLength(2);
  });

  it('redireciona uma só zona com replaceUrl e sem mostrar filtros', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');
    load([zones[0]]);
    await fixture.whenStable();
    expect(navigate).toHaveBeenCalledWith(['/g', 'norte'], { replaceUrl: true });
    expect(TestBed.inject(Router).url).toBe('/g/norte');
    expect(root().querySelector('[aria-label="Filtrar por zona"]')).toBeNull();
  });

  it('mostra erro quando o redirecionamento falha', async () => {
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(false);
    load([zones[0]]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root().textContent).toContain('Não foi possível carregar a página');
  });

  it('esconde secções vazias e não oferece marcação quando suspensa', () => {
    load(
      zones.map((zone) => ({
        ...zone,
        contacts: null,
        services: [],
        team: [],
        equipment: [],
        news: [],
        bookingAvailable: false,
      })),
    );
    expect(root().querySelector('#servicos')).toBeNull();
    expect(root().querySelector('#equipamentos')).toBeNull();
    expect(root().querySelector('#equipa')).toBeNull();
    expect(root().querySelector('#novidades')).toBeNull();
    expect(root().querySelector('a[href^="/marcar"]')).toBeNull();
    expect(root().querySelector('a[href^="tel:"]')).toBeNull();
    expect(root().querySelectorAll('#contactos article')).toHaveLength(2);
  });

  it('mostra todos os filtros de zona em várias linhas, sem deslocação lateral escondida', () => {
    load();
    const group = root().querySelector('[aria-label="Filtrar por zona"]')!;
    expect(group.classList.contains('flex-wrap')).toBe(true);
    expect(group.classList.contains('min-w-0')).toBe(true);
    expect(group.classList.contains('overflow-x-auto')).toBe(false);
  });

  it('shows header section navigation only from the lg breakpoint to avoid truncating the company name at 768 px', () => {
    load();
    const nav = root().querySelector<HTMLElement>('nav[aria-label="Secções da página"]')!;
    expect(nav).not.toBeNull();
    expect(nav.classList.contains('lg:flex')).toBe(true);
    expect(nav.classList.contains('md:flex')).toBe(false);
  });

  it('wraps a 100-character unbroken establishment name inside zone filter buttons in unselected and selected states', () => {
    const longName = 'A'.repeat(100);
    load([{ ...zones[0], clinicName: longName }, zones[1]]);

    const group = root().querySelector<HTMLElement>('[aria-label="Filtrar por zona"]')!;
    expect(group.classList.contains('min-w-0')).toBe(true);
    expect(group.classList.contains('flex-wrap')).toBe(true);

    const button = Array.from(group.querySelectorAll<HTMLButtonElement>('button')).find(
      (b) => b.textContent?.trim() === longName,
    )!;
    expect(button).not.toBeNull();
    expect(button.getAttribute('aria-pressed')).toBe('false');
    expect(button.classList.contains('max-w-full')).toBe(true);
    expect(button.classList.contains('whitespace-normal')).toBe(true);
    expect(button.classList.contains('wrap-anywhere')).toBe(true);

    button.click();
    params.next(convertToParamMap({ zona: 'norte' }));
    fixture.detectChanges();
    expect(button.getAttribute('aria-pressed')).toBe('true');
    expect(button.classList.contains('max-w-full')).toBe(true);
    expect(button.classList.contains('whitespace-normal')).toBe(true);
    expect(button.classList.contains('wrap-anywhere')).toBe(true);

    // The selected-zone pill in the hero must wrap too, or the page scrolls sideways.
    const pillText = Array.from(
      root().querySelectorAll<HTMLElement>('main span.rounded-full span'),
    ).find((item) => item.textContent?.trim() === longName)!;
    expect(pillText.classList.contains('wrap-anywhere')).toBe(true);
    expect(pillText.parentElement!.classList.contains('max-w-full')).toBe(true);
  });

  it('mantém a ligação discreta Área da equipa', () => {
    load();
    expect(root().querySelector('footer a[href="/entrar"]')?.textContent?.trim()).toBe(
      'Área da equipa',
    );
  });
  it('mostra estado vazio', () => {
    load([]);
    expect(root().textContent).toContain('Sem estabelecimentos disponíveis');
    expect(root().querySelector('[aria-label="Filtrar por zona"]')).toBeNull();
  });
  it('permite repetir após falha', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/home').flush('erro', { status: 500, statusText: 'Erro' });
    fixture.detectChanges();
    expect(root().textContent).toContain('Não foi possível carregar a página');
    root().querySelector<HTMLButtonElement>('button[gfButton]')?.click();
    load();
    expect(root().querySelectorAll('#servicos article')).toHaveLength(2);
  });
});
