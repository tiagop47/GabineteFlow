import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { computeDonutPercentages, DonutSlice, UiDonut } from './donut';

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [UiDonut],
  template: `
    <gf-donut
      [slices]="slices()"
      [total]="total()"
      [totalLabel]="totalLabel()"
      [valueFormat]="valueFormat()"
      [emptyText]="emptyText()"
    />
  `,
})
class DonutHost {
  readonly slices = signal<DonutSlice[]>([]);
  readonly total = signal<number | null>(null);
  readonly totalLabel = signal('Total');
  readonly valueFormat = signal<'currency' | 'integer'>('currency');
  readonly emptyText = signal('Sem receita registada neste dia.');
}

describe('UiDonut (gf-donut)', () => {
  it('calcula percentagens com arredondamento que soma exatamente 100,0 %', () => {
    expect(computeDonutPercentages([10, 10, 10])).toEqual([33.4, 33.3, 33.3]);
    expect(computeDonutPercentages([1, 2])).toEqual([33.3, 66.7]);
    expect(computeDonutPercentages([50, 50])).toEqual([50, 50]);
    expect(computeDonutPercentages([100, 0])).toEqual([100, 0]);
    expect(computeDonutPercentages([0, 0])).toEqual([0, 0]);
    expect(computeDonutPercentages([-15, 30])).toEqual([0, 100]);
  });

  it('mostra anel neutro e estado vazio quando o total é zero', () => {
    const fixture = TestBed.createComponent(DonutHost);
    fixture.componentInstance.slices.set([
      { label: 'Artigos', value: 0, tone: 'brand' },
      { label: 'Sessões', value: 0, tone: 'info' },
    ]);
    fixture.componentInstance.total.set(0);
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const svg = html.querySelector('svg')!;
    expect(svg.getAttribute('aria-hidden')).toBe('true');
    // Only the neutral background circle should render when there is no positive data.
    expect(svg.querySelectorAll('circle').length).toBe(1);
    expect(svg.querySelector('circle')!.getAttribute('stroke')).toBe('var(--color-line)');
    expect(html.textContent).toContain('Sem receita registada neste dia.');
    expect(html.querySelector('dl')?.textContent).toContain('0,0 %');
  });

  it('renderiza fatias com tokens, separador e legenda <dl> formatada em pt-PT', () => {
    const fixture = TestBed.createComponent(DonutHost);
    fixture.componentInstance.slices.set([
      { label: 'Artigos', value: 45, tone: 'brand' },
      { label: 'Sessões', value: 105, tone: 'info' },
    ]);
    fixture.componentInstance.total.set(150);
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const svg = html.querySelector('svg')!;
    const circles = Array.from(svg.querySelectorAll('circle'));
    // 1 base neutral ring + 2 slice arcs
    expect(circles.length).toBe(3);
    expect(circles[1].getAttribute('stroke')).toBe('var(--color-brand-700)');
    expect(circles[2].getAttribute('stroke')).toBe('var(--color-info)');

    const dl = html.querySelector('dl')!;
    expect(dl.textContent).toContain('Artigos');
    expect(dl.textContent).toContain('30,0 %');
    expect(dl.textContent).toContain('Sessões');
    expect(dl.textContent).toContain('70,0 %');
    expect(dl.textContent).toContain('150,00');
    expect(html.textContent).not.toContain('Sem receita registada neste dia.');
  });

  it('formata valores monetários com separador de milhares pt-PT e ajusta escala para totais longos', () => {
    const fixture = TestBed.createComponent(DonutHost);
    fixture.componentInstance.valueFormat.set('currency');
    fixture.componentInstance.slices.set([
      { label: 'Artigos', value: 345.5, tone: 'brand' },
      { label: 'Sessões', value: 980, tone: 'info' },
    ]);
    fixture.componentInstance.total.set(1325.5);
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const centerTotal = html.querySelector('[data-testid="donut-total"]')!;
    const normalizeSpaces = (s: string) => s.replace(/\u00a0/g, ' ').trim();
    expect(normalizeSpaces(centerTotal.textContent ?? '')).toBe('1 325,50 €');
    expect(normalizeSpaces(html.querySelector('dl')?.textContent ?? '')).toContain('1 325,50 €');
    expect(centerTotal.classList).toContain('text-sm');

    fixture.componentInstance.slices.set([
      { label: 'Artigos', value: 2345.67, tone: 'brand' },
      { label: 'Sessões', value: 10000, tone: 'info' },
    ]);
    fixture.componentInstance.total.set(12345.67);
    fixture.detectChanges();

    expect(normalizeSpaces(centerTotal.textContent ?? '')).toBe('12 345,67 €');
    expect(normalizeSpaces(html.querySelector('dl')?.textContent ?? '')).toContain('12 345,67 €');
    expect(centerTotal.classList).toContain('text-xs');
    expect(centerTotal.classList).toContain('whitespace-nowrap');
  });

  it('formata inteiros sem casas decimais quando valueFormat é integer', () => {
    const fixture = TestBed.createComponent(DonutHost);
    fixture.componentInstance.valueFormat.set('integer');
    fixture.componentInstance.slices.set([
      { label: 'Avulsas', value: 3, tone: 'brand' },
      { label: 'Packs', value: 5, tone: 'info' },
    ]);
    fixture.componentInstance.total.set(8);
    fixture.detectChanges();

    const html = fixture.nativeElement as HTMLElement;
    const dl = html.querySelector('dl')!;
    expect(dl.textContent).toContain('Avulsas');
    expect(dl.textContent).toContain('37,5 %');
    expect(dl.textContent).toContain('Packs');
    expect(dl.textContent).toContain('62,5 %');
    expect(dl.textContent).not.toContain('€');
  });
});
