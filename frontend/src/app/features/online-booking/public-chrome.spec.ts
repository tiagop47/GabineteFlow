import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { capitalizeLabel, publicTimeZoneNote, PublicHeader } from './public-chrome';

describe('Seletor de loja no cabeçalho público', () => {
  let fixture: ComponentFixture<PublicHeader>;
  let http: HttpTestingController;
  const stores = [
    { slug: 'atual', name: 'Loja atual', city: 'Lisboa' },
    { slug: 'outra', name: 'Outra loja', city: 'Porto' },
  ];
  const root = () => fixture.nativeElement as HTMLElement;
  const trigger = () => root().querySelector<HTMLButtonElement>('button[aria-expanded]')!;
  const open = () => {
    trigger().click();
    fixture.detectChanges();
  };
  const flush = () => {
    http.expectOne('/api/public/stores').flush({ stores });
    fixture.detectChanges();
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [PublicHeader],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PublicHeader);
    fixture.componentRef.setInput('slug', 'atual');
    fixture.componentRef.setInput('clinicName', 'Loja atual');
    fixture.componentRef.setInput('allowStoreSwitch', true);
    fixture.detectChanges();
  });
  afterEach(() => {
    http.verify();
    fixture.destroy();
  });

  it('consulta apenas ao abrir, mostra outras lojas e reutiliza a lista', () => {
    http.expectNone('/api/public/stores');
    expect(trigger().textContent).toContain('Loja atual');
    open();
    expect(root().querySelector('[role="status"]')?.textContent).toContain('A carregar');
    flush();
    const links = root().querySelectorAll('nav a');
    expect(links.length).toBe(1);
    expect(links[0].textContent).toContain('Outra loja');
    expect(links[0].textContent).toContain('Porto');
    expect(links[0].getAttribute('href')).toBe('/g/outra');
    trigger().click();
    fixture.detectChanges();
    open();
    http.expectNone('/api/public/stores');
  });

  it('mantém o percurso de marcação ao escolher outra loja', () => {
    fixture.componentRef.setInput('backToHome', true);
    fixture.detectChanges();
    open();
    flush();
    expect(root().querySelector('nav a')?.getAttribute('href')).toBe('/marcar/outra');
  });

  it('não oferece seletor quando o home indica uma única loja', () => {
    fixture.componentRef.setInput('hasOtherStores', false);
    fixture.detectChanges();
    expect(trigger()).toBeNull();
    http.expectNone('/api/public/stores');
    expect(root().querySelector('a')?.textContent).toContain('Loja atual');
  });

  it('fecha com Escape e devolve o foco ao botão', () => {
    open();
    flush();
    root().querySelector<HTMLAnchorElement>('nav a')!.focus();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    expect(root().querySelector('nav')).toBeNull();
    expect(document.activeElement).toBe(trigger());
    expect(trigger().getAttribute('aria-expanded')).toBe('false');
  });

  it('fecha ao clicar fora e devolve o foco', () => {
    open();
    flush();
    document.body.click();
    fixture.detectChanges();
    expect(root().querySelector('nav')).toBeNull();
    expect(document.activeElement).toBe(trigger());
  });

  it('mostra erro e permite repetir sem pedidos simultâneos', () => {
    open();
    trigger().click();
    fixture.detectChanges();
    open();
    http.expectOne('/api/public/stores').flush(null, { status: 500, statusText: 'Erro' });
    fixture.detectChanges();
    expect(root().querySelector('[role="alert"]')?.textContent).toContain('Não foi possível');
    root().querySelector<HTMLButtonElement>('nav button')!.click();
    fixture.detectChanges();
    flush();
    expect(root().querySelector('nav a')).not.toBeNull();
  });

  it('explica quando não existem outras lojas publicadas', () => {
    open();
    http.expectOne('/api/public/stores').flush({ stores: [stores[0]] });
    fixture.detectChanges();
    expect(root().querySelector('nav')?.textContent).toContain('Não há outras lojas publicadas');
    expect(root().querySelector('nav a')).toBeNull();
    trigger().click();
    fixture.detectChanges();
    expect(trigger()).toBeNull();
  });
});

describe('Utilitários públicos (public-chrome)', () => {
  afterEach(() => vi.restoreAllMocks());

  it('omite a nota de fuso quando coincide com o navegador e devolve nome amigável quando difere', () => {
    const localZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    expect(publicTimeZoneNote(null)).toBeNull();
    expect(publicTimeZoneNote('   ')).toBeNull();
    expect(publicTimeZoneNote(localZone)).toBeNull();
    const otherZone = localZone === 'Atlantic/Azores' ? 'Europe/Lisbon' : 'Atlantic/Azores';
    expect(publicTimeZoneNote(otherZone)).toBe(
      otherZone === 'Europe/Lisbon' ? 'Horas de Lisboa' : 'Horas dos Açores',
    );
  });

  it('devolve o fuso do estabelecimento sem falhar se Intl.DateTimeFormat lançar erro', () => {
    vi.spyOn(Intl, 'DateTimeFormat').mockImplementation(() => {
      throw new RangeError('Intl indisponível');
    });
    expect(publicTimeZoneNote('Europe/Lisbon')).toBe('Horas de Lisboa');
    expect(publicTimeZoneNote('America/Sao_Paulo')).toBe('Horas de Sao Paulo');
  });

  it('capitaliza rótulos de data isolados em pt-PT', () => {
    expect(capitalizeLabel('quinta-feira, 15 de outubro')).toBe('Quinta-feira, 15 de outubro');
    expect(capitalizeLabel('')).toBe('');
  });
});
