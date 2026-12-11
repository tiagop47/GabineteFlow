import { DestroyRef, Directive, ElementRef, afterNextRender, inject } from '@angular/core';

/**
 * Toggles edge-fade classes on the parent `.sales-chips-wrap` container when a
 * horizontal chip strip overflows on the left or right (UX-04).
 */
@Directive({
  selector: '[gfChipsScrollCue]',
})
export class ChipsScrollCue {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly destroyRef = inject(DestroyRef);

  constructor() {
    // Measure only after layout exists; earlier reads see zero widths.
    afterNextRender(() => this.watchOverflow());
  }

  private watchOverflow(): void {
    const scroller = this.host.nativeElement;
    const wrapper = scroller.parentElement;
    if (!wrapper) return;

    const update = () => {
      const maxScroll = scroller.scrollWidth - scroller.clientWidth;
      const hasStart = maxScroll > 1 && scroller.scrollLeft > 1;
      const hasEnd = maxScroll > 1 && scroller.scrollLeft < maxScroll - 1;
      wrapper.classList.toggle('sales-chips-overflow-start', hasStart);
      wrapper.classList.toggle('sales-chips-overflow-end', hasEnd);
    };

    update();
    scroller.addEventListener('scroll', update, { passive: true });

    const resizeObserver =
      typeof ResizeObserver !== 'undefined' ? new ResizeObserver(update) : null;
    resizeObserver?.observe(scroller);

    const mutationObserver =
      typeof MutationObserver !== 'undefined' ? new MutationObserver(update) : null;
    mutationObserver?.observe(scroller, { childList: true, subtree: true });

    this.destroyRef.onDestroy(() => {
      scroller.removeEventListener('scroll', update);
      resizeObserver?.disconnect();
      mutationObserver?.disconnect();
      wrapper.classList.remove('sales-chips-overflow-start', 'sales-chips-overflow-end');
    });
  }
}
