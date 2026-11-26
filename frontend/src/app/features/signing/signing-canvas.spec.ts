import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import {
  appendStrokePoint,
  countStrokePoints,
  MAX_POINTS_PER_STROKE,
  MAX_STROKES,
  MAX_TOTAL_POINTS,
  normalizeStrokePoint,
  SigningCanvas,
  startStroke,
  STROKE_COORD_MAX,
  strokesToSvgPaths,
} from './signing-canvas';
import { StrokePolyline } from './signing-api';

describe('signing-canvas', () => {
  it('normalizes pointer coordinates into clamped integers 0..4096', () => {
    const rect = { left: 100, top: 50, width: 400, height: 200 };

    expect(normalizeStrokePoint(100, 50, rect)).toEqual([0, 0]);
    expect(normalizeStrokePoint(500, 250, rect)).toEqual([STROKE_COORD_MAX, STROKE_COORD_MAX]);
    expect(normalizeStrokePoint(300, 150, rect)).toEqual([2048, 2048]);
    // Out-of-bounds values clamp cleanly and stay integers.
    expect(normalizeStrokePoint(10, -20, rect)).toEqual([0, 0]);
    expect(normalizeStrokePoint(999, 999, rect)).toEqual([STROKE_COORD_MAX, STROKE_COORD_MAX]);

    const mid = normalizeStrokePoint(233.33, 117.7, rect);
    expect(Number.isInteger(mid[0])).toBe(true);
    expect(Number.isInteger(mid[1])).toBe(true);
    expect(mid[0]).toBeGreaterThanOrEqual(0);
    expect(mid[0]).toBeLessThanOrEqual(STROKE_COORD_MAX);
  });

  it('enforces max 6 strokes, max 250 points per stroke, and max 1200 total points', () => {
    let strokes: StrokePolyline[] = [];
    for (let s = 0; s < MAX_STROKES; s++) {
      const started = startStroke(strokes, [s * 10, 10]);
      expect(started.limitReached).toBe(false);
      strokes = started.strokes;
    }
    expect(strokes.length).toBe(MAX_STROKES);

    // 7th stroke is rejected.
    const seventh = startStroke(strokes, [99, 99]);
    expect(seventh.limitReached).toBe(true);
    expect(seventh.strokes.length).toBe(MAX_STROKES);

    // Per-stroke limit: 250 points max.
    let single: StrokePolyline[] = [[0, 0]].map((p) => [p as [number, number]]);
    for (let i = 1; i < MAX_POINTS_PER_STROKE; i++) {
      const appended = appendStrokePoint(single, [i, i]);
      expect(appended.limitReached).toBe(false);
      single = appended.strokes;
    }
    expect(single[0].length).toBe(MAX_POINTS_PER_STROKE);
    const overflowPoint = appendStrokePoint(single, [500, 500]);
    expect(overflowPoint.limitReached).toBe(true);
    expect(overflowPoint.strokes[0].length).toBe(MAX_POINTS_PER_STROKE);

    // Total points limit: 1200 across strokes (5 strokes * 240 = 1200).
    let multi: StrokePolyline[] = [];
    for (let s = 0; s < 5; s++) {
      multi = startStroke(multi, [0, s * 100]).strokes;
      for (let p = 1; p < 240; p++) {
        multi = appendStrokePoint(multi, [p * 10, s * 100]).strokes;
      }
    }
    expect(countStrokePoints(multi)).toBe(MAX_TOTAL_POINTS);
    const totalOverflow = startStroke(multi, [10, 10]);
    expect(totalOverflow.limitReached).toBe(true);
    expect(countStrokePoints(totalOverflow.strokes)).toBe(MAX_TOTAL_POINTS);
  });

  it('deduplicates consecutive identical integer points and builds SVG paths', () => {
    let strokes = startStroke([], [100, 200]).strokes;
    strokes = appendStrokePoint(strokes, [100, 200]).strokes;
    expect(strokes[0].length).toBe(1);
    expect(strokesToSvgPaths(strokes)).toEqual(['M 100 200 L 100 200']);

    strokes = appendStrokePoint(strokes, [300, 400]).strokes;
    expect(strokesToSvgPaths(strokes)).toEqual(['M 100 200 L 300 400']);
  });

  it('renders canvas and emits normalized strokes on pointer events ignoring pressure', () => {
    TestBed.configureTestingModule({ imports: [SigningCanvas] });
    const fixture = TestBed.createComponent(SigningCanvas);
    fixture.detectChanges();

    const emitted: StrokePolyline[][] = [];
    fixture.componentInstance.strokesChange.subscribe((val) => {
      emitted.push(val);
      fixture.componentRef.setInput('strokes', val);
    });

    const canvas = fixture.nativeElement.querySelector('canvas') as HTMLCanvasElement;
    canvas.getBoundingClientRect = () =>
      ({
        left: 0,
        top: 0,
        width: 400,
        height: 200,
        right: 400,
        bottom: 200,
        x: 0,
        y: 0,
        toJSON: () => ({}),
      }) as DOMRect;

    const down = new MouseEvent('pointerdown', {
      clientX: 100,
      clientY: 100,
      button: 0,
    }) as unknown as PointerEvent;
    Object.defineProperty(down, 'pointerId', { value: 1 });
    Object.defineProperty(down, 'pointerType', { value: 'pen' });
    Object.defineProperty(down, 'pressure', { value: 0.87 });

    const move = new MouseEvent('pointermove', {
      clientX: 200,
      clientY: 100,
    }) as unknown as PointerEvent;
    Object.defineProperty(move, 'pointerId', { value: 1 });
    Object.defineProperty(move, 'pointerType', { value: 'pen' });
    Object.defineProperty(move, 'pressure', { value: 0.42 });

    const up = new MouseEvent('pointerup', {
      clientX: 200,
      clientY: 100,
    }) as unknown as PointerEvent;
    Object.defineProperty(up, 'pointerId', { value: 1 });

    canvas.dispatchEvent(down);
    canvas.dispatchEvent(move);
    canvas.dispatchEvent(up);

    expect(emitted.length).toBe(2);
    const finalStrokes = emitted[emitted.length - 1];
    expect(finalStrokes).toEqual([
      [
        [1024, 2048],
        [2048, 2048],
      ],
    ]);
    // Ensure only [x, y] pairs are kept (no pressure/tilt fields).
    expect(finalStrokes[0][0].length).toBe(2);
  });
});
