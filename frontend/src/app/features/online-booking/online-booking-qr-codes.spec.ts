import { CSP_NONCE } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { encodeQrMatrix } from '../../shared/qr/qr-svg';
import { OnlineBookingQrCodes } from './online-booking-qr-codes';

describe('Códigos QR da marcação online', () => {
  function setup(slug: string | null = 'clinica-central') {
    const fixture = TestBed.createComponent(OnlineBookingQrCodes);
    fixture.componentRef.setInput('slug', slug);
    fixture.componentRef.setInput('clinicName', 'Clínica Exemplo');
    fixture.componentRef.setInput('origin', 'https://app.exemplo.pt');
    fixture.detectChanges();
    return fixture;
  }

  function articles(fixture: ReturnType<typeof setup>): HTMLElement[] {
    return Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('article'),
    ) as HTMLElement[];
  }

  it('mostra uma dica calma enquanto o slug não estiver configurado', () => {
    for (const slug of [null, '', '   ']) {
      const fixture = setup(slug);
      const root = fixture.nativeElement as HTMLElement;
      expect(root.textContent).toContain('endereço público');
      expect(articles(fixture)).toHaveLength(0);
      expect(root.querySelector('svg')).toBeNull();
      fixture.destroy();
    }
  });

  it('renderiza três cartões QR com as ligações públicas quando o slug existe', () => {
    const fixture = setup();
    const cards = articles(fixture);
    expect(cards).toHaveLength(3);

    const urls = cards.map((card) => card.querySelector('p.break-all')?.textContent?.trim());
    expect(urls).toEqual([
      'https://app.exemplo.pt/g/clinica-central',
      'https://app.exemplo.pt/marcar/clinica-central',
      'https://app.exemplo.pt/marcar/clinica-central/conta',
    ]);

    for (const card of cards) {
      const svg = card.querySelector('svg');
      expect(svg?.querySelector('path')).not.toBeNull();
      expect(svg?.querySelector('rect')).not.toBeNull();
      expect(svg?.getAttribute('viewBox')).toMatch(/^0 0 \d+ \d+$/);
      expect(svg?.getAttribute('aria-label')).toBeTruthy();
      const title = card.querySelector('h3')?.textContent?.trim();
      const labels = Array.from(card.querySelectorAll('button'), (b) =>
        b.getAttribute('aria-label'),
      );
      expect(labels).toEqual([
        `Copiar link de ${title}`,
        `Descarregar SVG de ${title}`,
        `Descarregar PNG de ${title}`,
        `Imprimir cartaz de ${title}`,
      ]);
    }
    fixture.destroy();
  });

  it('usa a origem predefinida do browser quando origin não é indicada', () => {
    const fixture = TestBed.createComponent(OnlineBookingQrCodes);
    fixture.componentRef.setInput('slug', 'teste');
    fixture.detectChanges();
    const url = (fixture.nativeElement as HTMLElement)
      .querySelector('p.break-all')
      ?.textContent?.trim();
    expect(url).toBe(`${window.location.origin}/g/teste`);
    fixture.destroy();
  });

  it.each(['javascript:alert(1)//', 'ftp://exemplo.pt', 'não é url'])(
    'não gera códigos QR para a origem inválida %s',
    (origin) => {
      const fixture = TestBed.createComponent(OnlineBookingQrCodes);
      fixture.componentRef.setInput('slug', 'teste');
      fixture.componentRef.setInput('origin', origin);
      fixture.detectChanges();

      const root = fixture.nativeElement as HTMLElement;
      expect(articles(fixture)).toHaveLength(0);
      expect(root.querySelector('svg')).toBeNull();
      fixture.destroy();
    },
  );

  it('normaliza a origem para scheme, host e porta', () => {
    const fixture = setup();
    fixture.componentRef.setInput('origin', 'https://app.exemplo.pt:8443/caminho?x=1');
    fixture.detectChanges();
    const url = articles(fixture)[0].querySelector('p.break-all')?.textContent?.trim();
    expect(url).toBe('https://app.exemplo.pt:8443/g/clinica-central');
    fixture.destroy();
  });

  it('codifica o slug no caminho das ligações', () => {
    const fixture = setup('Clínica Central');
    const urls = articles(fixture).map((card) =>
      card.querySelector('p.break-all')?.textContent?.trim(),
    );
    expect(urls[0]).toBe('https://app.exemplo.pt/g/Cl%C3%ADnica%20Central');
    fixture.destroy();
  });

  it('confirma a cópia do link na área de transferência', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText },
      configurable: true,
    });
    const fixture = setup();
    const copyButton = articles(fixture)[0].querySelector('button')!;
    copyButton.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(writeText).toHaveBeenCalledWith('https://app.exemplo.pt/g/clinica-central');
    expect(articles(fixture)[0].textContent).toContain('Link copiado.');
    fixture.destroy();
  });

  it('avisa quando a cópia falha', async () => {
    const writeText = vi.fn().mockRejectedValue(new Error('denied'));
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText },
      configurable: true,
    });
    const fixture = setup();
    articles(fixture)[0].querySelector('button')!.click();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(articles(fixture)[0].textContent).toContain('Não foi possível copiar o link');
    fixture.destroy();
  });

  it.each([
    { format: 'svg', mime: 'image/svg+xml;charset=utf-8', button: 1 },
    { format: 'png', mime: 'image/png', button: 2 },
  ])('descarrega $format e liberta o URL temporário', ({ format, mime, button }) => {
    vi.useFakeTimers();
    const createObjectURL = vi.fn().mockReturnValue('blob:qr-test');
    const revokeObjectURL = vi.fn();
    class TestUrl extends URL {
      static override createObjectURL(blob: Blob | MediaSource): string {
        return createObjectURL(blob);
      }
      static override revokeObjectURL(url: string): void {
        revokeObjectURL(url);
      }
    }
    vi.stubGlobal('URL', TestUrl);
    try {
      const downloads: string[] = [];
      vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
        this: HTMLAnchorElement,
      ) {
        downloads.push(this.download);
        expect(this.href).toBe('blob:qr-test');
      });
      const context = {
        fillStyle: '',
        fillRect: vi.fn((...rect: number[]) => [context.fillStyle, ...rect]),
      };
      const getContext = vi
        .spyOn(HTMLCanvasElement.prototype, 'getContext')
        .mockReturnValue(context as unknown as CanvasRenderingContext2D);
      const toBlob = vi.spyOn(HTMLCanvasElement.prototype, 'toBlob').mockImplementation(function (
        this: HTMLCanvasElement,
        callback,
        type,
      ) {
        expect(this.width).toBe(1024);
        expect(this.height).toBe(1024);
        callback(new Blob(['png'], { type }));
      });
      const fixture = setup();
      articles(fixture)[0].querySelectorAll('button')[button].click();
      expect(createObjectURL).toHaveBeenCalledOnce();
      expect(createObjectURL).toHaveBeenCalledWith(expect.objectContaining({ type: mime }));
      expect(downloads).toEqual([`qr-clinica-central-pagina.${format}`]);
      if (format === 'png') {
        expect(getContext).toHaveBeenCalledExactlyOnceWith('2d');
        expect(toBlob).toHaveBeenCalledExactlyOnceWith(expect.any(Function), 'image/png');
        const matrix = encodeQrMatrix('https://app.exemplo.pt/g/clinica-central');
        const moduleSize = Math.floor(1024 / (matrix.length + 8));
        const offset = Math.floor((1024 - matrix.length * moduleSize) / 2);
        const rectangles = matrix.flatMap((row, y) =>
          row.flatMap((dark, x) =>
            dark
              ? [
                  [
                    'black',
                    offset + x * moduleSize,
                    offset + y * moduleSize,
                    moduleSize,
                    moduleSize,
                  ],
                ]
              : [],
          ),
        );
        expect(context.fillRect.mock.results.map(({ value }) => value)).toEqual([
          ['white', 0, 0, 1024, 1024],
          ...rectangles,
        ]);
      } else {
        expect(getContext).not.toHaveBeenCalled();
      }
      expect(revokeObjectURL).not.toHaveBeenCalled();
      vi.runOnlyPendingTimers();
      expect(revokeObjectURL).toHaveBeenCalledExactlyOnceWith('blob:qr-test');
      fixture.destroy();
    } finally {
      vi.restoreAllMocks();
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });

  it('avisa quando o navegador bloqueia a janela de impressão', () => {
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    try {
      const fixture = setup();
      const printButton = Array.from(articles(fixture)[0].querySelectorAll('button')).find(
        (b) => b.textContent?.trim() === 'Imprimir cartaz',
      )!;
      printButton.click();
      fixture.detectChanges();
      expect(articles(fixture)[0].textContent).toContain('bloqueou a janela de impressão');
      fixture.destroy();
    } finally {
      open.mockRestore();
    }
  });

  it('escreve o cartaz sem scripts e imprime a partir da janela principal', () => {
    TestBed.configureTestingModule({
      providers: [{ provide: CSP_NONCE, useValue: 'test-style-nonce' }],
    });
    const write = vi.fn();
    const close = vi.fn();
    const focus = vi.fn();
    const print = vi.fn();
    const fakeWindow = { document: { write, close }, opener: {}, focus, print };
    const open = vi.spyOn(window, 'open').mockReturnValue(fakeWindow as unknown as Window);
    try {
      const fixture = TestBed.createComponent(OnlineBookingQrCodes);
      fixture.componentRef.setInput('slug', 'teste');
      fixture.componentRef.setInput('clinicName', 'Clínica <b>Exemplo</b>');
      fixture.componentRef.setInput('origin', 'https://app.exemplo.pt');
      fixture.detectChanges();
      const printButton = Array.from(articles(fixture)[0].querySelectorAll('button')).find(
        (b) => b.textContent?.trim() === 'Imprimir cartaz',
      )!;
      printButton.click();

      expect(write).toHaveBeenCalledOnce();
      const html = write.mock.calls[0][0] as string;
      expect(html).toContain('<style nonce="test-style-nonce">');
      expect(html).toContain('<svg');
      expect(html).toContain('Clínica &lt;b&gt;Exemplo&lt;/b&gt;');
      expect(html).toContain('Página do gabinete');
      expect(html).toContain('https://app.exemplo.pt/g/teste');
      expect(html).not.toMatch(/<script\b/i);
      expect(close).toHaveBeenCalledOnce();
      expect(focus).toHaveBeenCalledOnce();
      expect(print).toHaveBeenCalledOnce();
      expect(write.mock.invocationCallOrder[0]).toBeLessThan(close.mock.invocationCallOrder[0]);
      expect(close.mock.invocationCallOrder[0]).toBeLessThan(focus.mock.invocationCallOrder[0]);
      expect(focus.mock.invocationCallOrder[0]).toBeLessThan(print.mock.invocationCallOrder[0]);
      expect(fakeWindow.opener).toBeNull();
      fixture.destroy();
    } finally {
      open.mockRestore();
    }
  });
});
