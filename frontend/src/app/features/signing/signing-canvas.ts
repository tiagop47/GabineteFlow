import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  input,
  OnDestroy,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { StrokePoint, StrokePolyline } from './signing-api';

export const STROKE_COORD_MIN = 0;
export const STROKE_COORD_MAX = 4096;
export const MAX_STROKES = 6;
export const MAX_POINTS_PER_STROKE = 250;
export const MAX_TOTAL_POINTS = 1200;

export interface CanvasBounds {
  left: number;
  top: number;
  width: number;
  height: number;
}

/** Clamps and quantizes pointer coordinates to integer 0..4096; ignores pressure, tilt and velocity. */
export function normalizeStrokePoint(
  clientX: number,
  clientY: number,
  rect: CanvasBounds,
): StrokePoint {
  if (rect.width <= 0 || rect.height <= 0) return [0, 0];
  const rx = (clientX - rect.left) / rect.width;
  const ry = (clientY - rect.top) / rect.height;
  const x = Math.round(
    Math.min(STROKE_COORD_MAX, Math.max(STROKE_COORD_MIN, rx * STROKE_COORD_MAX)),
  );
  const y = Math.round(
    Math.min(STROKE_COORD_MAX, Math.max(STROKE_COORD_MIN, ry * STROKE_COORD_MAX)),
  );
  return [x, y];
}

export function countStrokePoints(strokes: readonly StrokePolyline[]): number {
  let total = 0;
  for (const stroke of strokes) total += stroke.length;
  return total;
}

/**
 * Pure stroke builder enforcing MAX_STROKES (6), MAX_POINTS_PER_STROKE (250) and MAX_TOTAL_POINTS (1200).
 * Deduplicates consecutive identical integer points to keep payloads compact.
 */
export function startStroke(
  strokes: readonly StrokePolyline[],
  point: StrokePoint,
): { strokes: StrokePolyline[]; limitReached: boolean } {
  if (strokes.length >= MAX_STROKES || countStrokePoints(strokes) >= MAX_TOTAL_POINTS) {
    return { strokes: [...strokes], limitReached: true };
  }
  return { strokes: [...strokes, [point]], limitReached: false };
}

export function appendStrokePoint(
  strokes: readonly StrokePolyline[],
  point: StrokePoint,
): { strokes: StrokePolyline[]; limitReached: boolean } {
  if (strokes.length === 0) return startStroke(strokes, point);
  const last = strokes[strokes.length - 1];
  const prev = last[last.length - 1];
  if (prev && prev[0] === point[0] && prev[1] === point[1]) {
    return { strokes: [...strokes], limitReached: false };
  }
  if (last.length >= MAX_POINTS_PER_STROKE || countStrokePoints(strokes) >= MAX_TOTAL_POINTS) {
    return { strokes: [...strokes], limitReached: true };
  }
  const updated = [...strokes.slice(0, -1), [...last, point]];
  return { strokes: updated, limitReached: false };
}

/** Converts normalized 0..4096 polylines into SVG path `d` strings for exact printable copies. */
export function strokesToSvgPaths(strokes: readonly StrokePolyline[]): string[] {
  const paths: string[] = [];
  for (const stroke of strokes) {
    if (stroke.length === 0) continue;
    if (stroke.length === 1) {
      const [x, y] = stroke[0];
      paths.push(`M ${x} ${y} L ${x} ${y}`);
      continue;
    }
    const [startX, startY] = stroke[0];
    let d = `M ${startX} ${startY}`;
    for (let i = 1; i < stroke.length; i++) {
      d += ` L ${stroke[i][0]} ${stroke[i][1]}`;
    }
    paths.push(d);
  }
  return paths;
}

@Component({
  selector: 'gf-signing-canvas',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="flex flex-col gap-2">
      <div
        #frame
        class="signing-canvas-frame relative w-full overflow-hidden rounded-md border border-line-strong bg-surface"
        [class.opacity-60]="disabled()"
      >
        <canvas
          #canvas
          class="signing-canvas block h-full w-full select-none"
          role="img"
          [attr.aria-label]="ariaLabel()"
          (pointerdown)="onPointerDown($event)"
          (pointermove)="onPointerMove($event)"
          (pointerup)="onPointerEnd($event)"
          (pointercancel)="onPointerEnd($event)"
          (lostpointercapture)="onPointerEnd($event)"
        ></canvas>
        @if (strokes().length === 0) {
          <p
            class="pointer-events-none absolute inset-0 m-0 flex items-center justify-center p-4 text-center text-sm text-muted select-none"
            aria-hidden="true"
          >
            Assine nesta área com o dedo ou caneta
          </p>
        }
      </div>
      <div class="flex flex-wrap items-center justify-between gap-2 text-xs text-muted">
        <span>
          Traços:
          <strong class="text-ink tabular-nums">{{ strokes().length }}/{{ maxStrokes }}</strong>
        </span>
        @if (limitNotice()) {
          <span role="status" class="font-medium text-warning">
            {{ limitNotice() }}
          </span>
        }
      </div>
    </div>
  `,
  styles: `
    .signing-canvas-frame {
      height: 13rem;
    }
    @media (min-width: 768px) {
      .signing-canvas-frame {
        height: 15rem;
      }
    }
    .signing-canvas {
      touch-action: none;
      cursor: crosshair;
    }
  `,
})
export class SigningCanvas implements AfterViewInit, OnDestroy {
  readonly strokes = input<readonly StrokePolyline[]>([]);
  readonly disabled = input(false);
  readonly strokesChange = output<StrokePolyline[]>();

  private readonly canvasRef = viewChild<ElementRef<HTMLCanvasElement>>('canvas');
  private readonly frameRef = viewChild<ElementRef<HTMLDivElement>>('frame');

  protected readonly maxStrokes = MAX_STROKES;
  protected readonly limitNotice = signal('');
  protected readonly ariaLabel = computed(() =>
    this.strokes().length > 0
      ? `Área de assinatura preenchida com ${this.strokes().length} traço(s).`
      : 'Área de assinatura vazia. Assine nesta área.',
  );

  private activePointerId: number | null = null;
  private resizeObserver: ResizeObserver | null = null;

  constructor() {
    effect(() => {
      const current = this.strokes();
      if (current.length === 0) this.limitNotice.set('');
      this.redraw(current);
    });
  }

  ngAfterViewInit(): void {
    this.syncCanvasSize();
    const frame = this.frameRef()?.nativeElement;
    if (frame && typeof ResizeObserver !== 'undefined') {
      this.resizeObserver = new ResizeObserver(() => this.syncCanvasSize());
      this.resizeObserver.observe(frame);
    }
  }

  ngOnDestroy(): void {
    this.resizeObserver?.disconnect();
    this.resizeObserver = null;
  }

  clear(): void {
    this.activePointerId = null;
    this.limitNotice.set('');
    this.strokesChange.emit([]);
  }

  protected onPointerDown(event: PointerEvent): void {
    if (this.disabled()) return;
    if (event.button !== 0 && event.pointerType === 'mouse') return;
    if (this.activePointerId !== null) return;

    const canvas = this.canvasRef()?.nativeElement;
    if (!canvas) return;
    event.preventDefault();

    const point = normalizeStrokePoint(
      event.clientX,
      event.clientY,
      canvas.getBoundingClientRect(),
    );
    const result = startStroke(this.strokes(), point);
    if (result.limitReached) {
      this.limitNotice.set(
        'Atingiu o limite de traços da assinatura. Use «Limpar» para recomeçar.',
      );
      return;
    }

    this.activePointerId = event.pointerId;
    if (typeof canvas.setPointerCapture === 'function') {
      try {
        canvas.setPointerCapture(event.pointerId);
      } catch {
        /* Synthetic pointer events in tests may not have an active pointer to capture. */
      }
    }
    this.limitNotice.set('');
    this.strokesChange.emit(result.strokes);
  }

  protected onPointerMove(event: PointerEvent): void {
    if (this.disabled() || this.activePointerId !== event.pointerId) return;
    const canvas = this.canvasRef()?.nativeElement;
    if (!canvas) return;
    event.preventDefault();

    const point = normalizeStrokePoint(
      event.clientX,
      event.clientY,
      canvas.getBoundingClientRect(),
    );
    const result = appendStrokePoint(this.strokes(), point);
    if (result.limitReached) {
      this.limitNotice.set('Atingiu o limite de pontos deste traço.');
      return;
    }
    if (result.strokes !== this.strokes()) {
      this.strokesChange.emit(result.strokes);
    }
  }

  protected onPointerEnd(event: PointerEvent): void {
    if (this.activePointerId !== event.pointerId) return;
    const canvas = this.canvasRef()?.nativeElement;
    if (canvas && typeof canvas.releasePointerCapture === 'function') {
      try {
        if (canvas.hasPointerCapture?.(event.pointerId)) {
          canvas.releasePointerCapture(event.pointerId);
        }
      } catch {
        /* Ignore release errors on synthetic events. */
      }
    }
    this.activePointerId = null;
  }

  private syncCanvasSize(): void {
    const canvas = this.canvasRef()?.nativeElement;
    const frame = this.frameRef()?.nativeElement;
    if (!canvas || !frame) return;
    const rect = frame.getBoundingClientRect();
    const dpr =
      typeof window !== 'undefined' ? Math.max(1, Math.min(3, window.devicePixelRatio || 1)) : 1;
    const width = Math.max(1, Math.round(rect.width * dpr));
    const height = Math.max(1, Math.round(rect.height * dpr));
    if (canvas.width !== width || canvas.height !== height) {
      canvas.width = width;
      canvas.height = height;
    }
    this.redraw(this.strokes());
  }

  private redraw(strokes: readonly StrokePolyline[]): void {
    const canvas = this.canvasRef()?.nativeElement;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    const width = canvas.width || 1;
    const height = canvas.height || 1;
    ctx.clearRect(0, 0, width, height);
    if (strokes.length === 0) return;

    const strokeColor =
      typeof getComputedStyle === 'function'
        ? getComputedStyle(canvas).getPropertyValue('--color-ink').trim() || 'currentColor'
        : 'currentColor';
    const dpr =
      typeof window !== 'undefined' ? Math.max(1, Math.min(3, window.devicePixelRatio || 1)) : 1;

    ctx.strokeStyle = strokeColor;
    ctx.fillStyle = strokeColor;
    ctx.lineWidth = 2.5 * dpr;
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';

    for (const stroke of strokes) {
      this.drawStroke(ctx, stroke, width, height, dpr);
    }
  }

  private drawStroke(
    ctx: CanvasRenderingContext2D,
    stroke: StrokePolyline,
    width: number,
    height: number,
    dpr: number,
  ): void {
    if (stroke.length === 0) return;
    if (stroke.length === 1) {
      const x = (stroke[0][0] / STROKE_COORD_MAX) * width;
      const y = (stroke[0][1] / STROKE_COORD_MAX) * height;
      ctx.beginPath();
      ctx.arc(x, y, 1.5 * dpr, 0, Math.PI * 2);
      ctx.fill();
      return;
    }
    ctx.beginPath();
    for (let i = 0; i < stroke.length; i++) {
      const x = (stroke[i][0] / STROKE_COORD_MAX) * width;
      const y = (stroke[i][1] / STROKE_COORD_MAX) * height;
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.stroke();
  }
}
