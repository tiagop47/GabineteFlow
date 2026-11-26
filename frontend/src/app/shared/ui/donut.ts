import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

export type DonutTone = 'brand' | 'info' | 'warning' | 'success' | 'muted' | 'danger';

export interface DonutSlice {
  label: string;
  value: number;
  tone: DonutTone;
}

export interface DonutComputedSlice extends DonutSlice {
  percent: number;
  percentText: string;
  valueText: string;
  stroke: string;
  swatchClass: string;
  dashArray: string;
  dashOffset: number;
  hasArc: boolean;
}

const RADIUS = 60;
const CIRCUMFERENCE = 2 * Math.PI * RADIUS;
const SLICE_GAP = 2.5;

const TONE_STYLES: Record<DonutTone, { stroke: string; swatchClass: string }> = {
  brand: { stroke: 'var(--color-brand-700)', swatchClass: 'bg-brand-700' },
  info: { stroke: 'var(--color-info)', swatchClass: 'bg-info' },
  warning: { stroke: 'var(--color-warning)', swatchClass: 'bg-warning' },
  success: { stroke: 'var(--color-success)', swatchClass: 'bg-success' },
  muted: { stroke: 'var(--color-muted)', swatchClass: 'bg-muted' },
  danger: { stroke: 'var(--color-danger)', swatchClass: 'bg-danger' },
};

// `useGrouping: 'always'` is ES2023+ (supported in all target browsers/Node) and matches
// Angular's `currency: 'EUR'` pipe in pt-PT so 4-digit totals also use the thousands separator.
const currencyFormatter = new Intl.NumberFormat('pt-PT', {
  style: 'currency',
  currency: 'EUR',
  useGrouping: 'always',
} as unknown as Intl.NumberFormatOptions);

const integerFormatter = new Intl.NumberFormat('pt-PT', {
  maximumFractionDigits: 0,
  useGrouping: 'always',
} as unknown as Intl.NumberFormatOptions);

const percentFormatter = new Intl.NumberFormat('pt-PT', {
  minimumFractionDigits: 1,
  maximumFractionDigits: 1,
});

/**
 * Distributes 100.0% across positive slices using the largest-remainder method (0.1% steps)
 * so displayed percentages always sum to 100,0 % when there is any positive value.
 */
export function computeDonutPercentages(values: readonly number[]): number[] {
  const positives = values.map((v) => (Number.isFinite(v) && v > 0 ? v : 0));
  const total = positives.reduce((sum, v) => sum + v, 0);
  if (total <= 0) return values.map(() => 0);

  const exactTenths = positives.map((v) => (v / total) * 1000);
  const floors = exactTenths.map((t) => Math.floor(t));
  const remainder = 1000 - floors.reduce((sum, t) => sum + t, 0);

  const order = exactTenths
    .map((t, index) => ({ index, frac: t - floors[index], positive: positives[index] > 0 }))
    .filter((item) => item.positive)
    .sort((a, b) => b.frac - a.frac || a.index - b.index);

  for (let i = 0; i < remainder && i < order.length; i++) {
    floors[order[i].index] += 1;
  }

  return floors.map((t) => t / 10);
}

export function formatDonutValue(value: number, format: 'currency' | 'integer'): string {
  return format === 'currency' ? currencyFormatter.format(value) : integerFormatter.format(value);
}

export function formatDonutPercent(percent: number): string {
  return `${percentFormatter.format(percent)} %`;
}

/**
 * Native SVG donut chart with token-only colours, centered total and accessible `<dl>` legend
 * (docs/UI-GUIDELINES.md §5).
 *
 *   <gf-donut
 *     [slices]="[
 *       { label: 'Artigos', value: 45, tone: 'brand' },
 *       { label: 'Sessões', value: 105, tone: 'info' },
 *     ]"
 *     [total]="150"
 *     totalLabel="Total"
 *     valueFormat="currency"
 *   />
 */
@Component({
  selector: 'gf-donut',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 @container' },
  template: `
    <div class="flex flex-col items-center gap-6 @sm:flex-row @sm:items-center">
      <div class="relative h-40 w-40 shrink-0">
        <svg viewBox="0 0 160 160" class="h-full w-full" aria-hidden="true" focusable="false">
          <circle
            cx="80"
            cy="80"
            [attr.r]="radius"
            fill="none"
            stroke="var(--color-line)"
            stroke-width="22"
          />
          @if (hasPositiveData()) {
            <g transform="rotate(-90 80 80)">
              @for (slice of computedSlices(); track slice.label) {
                @if (slice.hasArc) {
                  <circle
                    cx="80"
                    cy="80"
                    [attr.r]="radius"
                    fill="none"
                    [attr.stroke]="slice.stroke"
                    stroke-width="22"
                    [attr.stroke-dasharray]="slice.dashArray"
                    [attr.stroke-dashoffset]="slice.dashOffset"
                  />
                }
              }
            </g>
          }
        </svg>
        <div
          class="pointer-events-none absolute inset-0 flex flex-col items-center justify-center px-3 text-center"
          aria-hidden="true"
        >
          <span class="text-xs font-medium text-muted">{{ totalLabel() }}</span>
          <span
            class="mt-0.5 font-semibold whitespace-nowrap text-ink tabular-nums"
            [class.text-xs]="isCompactTotal()"
            [class.text-sm]="valueFormat() === 'currency' && !isCompactTotal()"
            [class.leading-tight]="valueFormat() === 'currency'"
            [class.text-base]="valueFormat() !== 'currency' && !isCompactTotal()"
            data-testid="donut-total"
            >{{ totalText() }}</span
          >
        </div>
      </div>

      <div class="w-full min-w-0 flex-1">
        @if (isEmpty()) {
          <p class="m-0 text-sm text-muted">{{ emptyText() }}</p>
        }
        <dl class="m-0 space-y-2.5" [class.mt-3]="isEmpty()">
          @for (slice of computedSlices(); track slice.label) {
            <div class="flex items-center justify-between gap-3 text-sm">
              <dt class="flex min-w-0 items-center gap-2 font-medium text-ink">
                <span
                  class="h-3 w-3 shrink-0 rounded-sm"
                  [class]="slice.swatchClass"
                  aria-hidden="true"
                ></span>
                <span class="truncate">{{ slice.label }}</span>
              </dt>
              <dd class="m-0 flex shrink-0 items-baseline gap-2 text-right tabular-nums">
                <span class="font-semibold text-ink">{{ slice.valueText }}</span>
                <span class="w-14 text-xs text-muted">{{ slice.percentText }}</span>
              </dd>
            </div>
          }
          <div class="flex items-center justify-between gap-3 border-t border-line pt-2 text-sm">
            <dt class="font-semibold text-ink">{{ totalLabel() }}</dt>
            <dd class="m-0 font-semibold text-ink tabular-nums">{{ totalText() }}</dd>
          </div>
        </dl>
      </div>
    </div>
  `,
})
export class UiDonut {
  readonly slices = input.required<readonly DonutSlice[]>();
  readonly total = input<number | null>(null);
  readonly totalLabel = input<string>('Total');
  readonly valueFormat = input<'currency' | 'integer'>('integer');
  readonly emptyText = input<string>('Sem valores registados neste dia.');

  protected readonly radius = RADIUS;

  protected readonly resolvedTotal = computed(() => {
    const explicit = this.total();
    if (explicit !== null) return explicit;
    return this.slices().reduce((sum, s) => sum + s.value, 0);
  });

  protected readonly totalText = computed(() =>
    formatDonutValue(this.resolvedTotal(), this.valueFormat()),
  );

  protected readonly isCompactTotal = computed(() => this.totalText().length >= 11);

  protected readonly hasPositiveData = computed(() =>
    this.slices().some((slice) => Number.isFinite(slice.value) && slice.value > 0),
  );

  protected readonly isEmpty = computed(
    () => !this.hasPositiveData() && this.resolvedTotal() === 0,
  );

  protected readonly computedSlices = computed<DonutComputedSlice[]>(() => {
    const raw = this.slices();
    const format = this.valueFormat();
    const percentages = computeDonutPercentages(raw.map((s) => s.value));
    const positiveValues = raw.map((s) => (Number.isFinite(s.value) && s.value > 0 ? s.value : 0));
    const positiveTotal = positiveValues.reduce((sum, v) => sum + v, 0);
    const positiveCount = positiveValues.filter((v) => v > 0).length;
    const gap = positiveCount > 1 ? SLICE_GAP : 0;

    let cumulativeLength = 0;

    return raw.map((slice, index) => {
      const positive = positiveValues[index];
      const hasArc = positiveTotal > 0 && positive > 0;
      const rawLength = hasArc ? (positive / positiveTotal) * CIRCUMFERENCE : 0;
      const dashLength = hasArc ? Math.max(0.5, rawLength - gap) : 0;
      const dashOffset = -(cumulativeLength + (hasArc ? gap / 2 : 0));
      if (hasArc) {
        cumulativeLength += rawLength;
      }

      const style = TONE_STYLES[slice.tone];
      const percent = percentages[index];

      return {
        ...slice,
        percent,
        percentText: formatDonutPercent(percent),
        valueText: formatDonutValue(slice.value, format),
        stroke: style.stroke,
        swatchClass: style.swatchClass,
        dashArray: `${dashLength} ${CIRCUMFERENCE}`,
        dashOffset,
        hasArc,
      };
    });
  });
}
