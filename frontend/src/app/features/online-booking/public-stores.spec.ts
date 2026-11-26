import { ChangeDetectionStrategy, Component } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Meta, Title } from '@angular/platform-browser';
import { provideRouter, Router } from '@angular/router';
import { PublicStoreItem } from './online-booking-api';
import { PublicStores } from './public-stores';

@Component({ template: '', changeDetection: ChangeDetectionStrategy.OnPush })
class StorePageStub {}

describe('Escolha de estabelecimento (/lojas)', () => {
  let fixture: ComponentFixture<PublicStores>;
  let http: HttpTestingController;
  let title: Title;
  let meta: Meta;

  const stores: PublicStoreItem[] = [
    {
      slug: 'espaco-lousada',
      name: 'Espaço Lousada',
      addressLine: 'Rua Central, 10',
      postalCode: '4620-000',
      city: 'Lousada',
      phone: '+351 255 000 001',
      coverImageUrl: '/api/public/booking/espaco-lousada/cover',
      bookingEnabled: true,
    },
    {
      slug: 'espaco-paredes',
      name: 'Espaço Paredes',
      addressLine: null,
      postalCode: '4590-000',
      city: 'Paredes',
      phone: null,
      coverImageUrl: null,
      bookingEnabled: false,
    },
    {
      slug: 'espaco-penafiel',
      name: 'Espaço Penafiel',
      addressLine: 'Avenida Sul, 5',
      postalCode: '4560-000',
      city: 'Penafiel',
      phone: '---',
      coverImageUrl: null,
      bookingEnabled: true,
    },
  ];

  const root = () => fixture.nativeElement as HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [PublicStores],
      providers: [
        provideRouter([
          { path: 'lojas', component: PublicStores },
          { path: 'g/:slug', component: StorePageStub },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    title = TestBed.inject(Title);
    meta = TestBed.inject(Meta);
    title.setTitle('GabineteFlow');
    meta.removeTag('name="description"');
    fixture = TestBed.createComponent(PublicStores);
  });

  afterEach(() => {
    http.verify();
    fixture.destroy();
  });

  it('mostra esqueleto enquanto carrega e lista os estabelecimentos com estado, ações e contactos', () => {
    fixture.detectChanges();
    expect(root().querySelector('.sr-only[role="status"]')?.textContent).toContain(
      'A carregar estabelecimentos.',
    );
    expect(root().querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);

    http.expectOne('/api/public/stores').flush({ stores });
    fixture.detectChanges();

    expect(title.getTitle()).toBe('Estabelecimentos · GabineteFlow');
    const description = meta.getTag('name="description"')?.getAttribute('content') ?? '';
    expect(description).toContain('estabelecimento');
    expect(description).not.toContain('consulta');
    expect(description).not.toContain('loja');

    const cards = root().querySelectorAll('article');
    expect(cards).toHaveLength(3);
    expect(cards[0].textContent).toContain('Espaço Lousada');
    expect(cards[0].textContent).toContain('Rua Central, 10, 4620-000 Lousada');
    expect(cards[0].textContent).toContain('+351 255 000 001');
    expect(cards[0].querySelector('[data-testid="store-status-badge"]')?.textContent?.trim()).toBe(
      'Marcação online',
    );
    const cover = cards[0].querySelector('img');
    expect(cover?.getAttribute('src')).toContain('/api/public/booking/espaco-lousada/cover');
    expect(cover?.getAttribute('alt')).toBe('');

    expect(root().querySelector('h1')?.textContent?.trim()).toBe('Escolha o estabelecimento');

    const links = Array.from(cards[0].querySelectorAll<HTMLAnchorElement>('a[gfButton]'));
    expect(links.map((a) => a.getAttribute('href'))).toEqual([
      '/marcar/espaco-lousada',
      '/g/espaco-lousada',
    ]);
    expect(links[0].textContent?.trim()).toBe('Marcar: Espaço Lousada');
    expect(links[1].textContent?.trim()).toBe('Ver página: Espaço Lousada');

    // Estabelecimento sem marcação online não oferece «Marcar», mostra estado e capa neutra.
    const paredes = cards[1].querySelectorAll('a[gfButton]');
    expect(paredes).toHaveLength(1);
    expect(paredes[0].getAttribute('href')).toBe('/g/espaco-paredes');
    expect(cards[1].querySelector('[data-testid="store-status-badge"]')?.textContent?.trim()).toBe(
      'Só informações',
    );
    expect(cards[1].querySelector('img')).toBeNull();
    expect(cards[1].querySelector('[data-testid="store-cover-placeholder"]')).not.toBeNull();

    // Telefone sem algarismos fica como texto, sem ligação tel:.
    const penafiel = cards[2];
    expect(penafiel.querySelector('a[href^="tel:"]')).toBeNull();
    expect(penafiel.textContent).toContain('---');

    // Uma capa indisponível cai para a ilustração neutra sem afetar o cartão.
    cover?.dispatchEvent(new Event('error'));
    fixture.detectChanges();
    expect(cards[0].querySelector('img')).toBeNull();
    expect(cards[0].querySelector('[data-testid="store-cover-placeholder"]')).not.toBeNull();
    expect(cards[0].textContent).toContain('Espaço Lousada');
  });

  it('redireciona para a página do estabelecimento quando só existe um publicado', async () => {
    fixture.detectChanges();
    http.expectOne('/api/public/stores').flush({ stores: [stores[0]] });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(TestBed.inject(Router).url).toBe('/g/espaco-lousada');
  });

  it('mostra erro quando o redirecionamento de estabelecimento único falha', async () => {
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(false);
    fixture.detectChanges();
    http.expectOne('/api/public/stores').flush({ stores: [stores[0]] });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root().textContent).toContain('Não foi possível carregar a página');
    expect(root().querySelector('.sr-only[role="status"]')).toBeNull();
  });

  it('mostra o link discreto «Área da equipa» para /entrar', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/stores').flush({ stores });
    fixture.detectChanges();

    const link = root().querySelector<HTMLAnchorElement>('footer a[href="/entrar"]');
    expect(link?.textContent?.trim()).toBe('Área da equipa');
  });

  it('mostra estado vazio quando não há estabelecimentos publicados', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/stores').flush({ stores: [] });
    fixture.detectChanges();
    expect(root().textContent).toContain('Sem estabelecimentos disponíveis');
    expect(root().querySelectorAll('article')).toHaveLength(0);
  });

  it('mostra erro com repetição quando a leitura falha', () => {
    fixture.detectChanges();
    http.expectOne('/api/public/stores').flush('erro', { status: 500, statusText: 'Erro' });
    fixture.detectChanges();
    expect(root().textContent).toContain('Não foi possível carregar a página');

    const retry = root().querySelector<HTMLButtonElement>('button[gfButton]');
    expect(retry?.textContent?.trim()).toBe('Tentar novamente');
    retry?.click();
    fixture.detectChanges();
    http.expectOne('/api/public/stores').flush({ stores });
    fixture.detectChanges();
    expect(root().querySelectorAll('article')).toHaveLength(3);
  });
});
