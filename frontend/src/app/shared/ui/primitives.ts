import {
  ChangeDetectionStrategy,
  Component,
  computed,
  Directive,
  ElementRef,
  inject,
  input,
} from '@angular/core';

const focus =
  'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-700';

/** Native controls retain keyboard, form, disabled and link semantics. */
@Directive({
  selector: 'button[gfButton], a[gfButton]',
  host: { '[class]': 'classes()', '[attr.type]': 'isButton ? type() : null' },
})
export class UiButton {
  protected readonly isButton = inject(ElementRef<HTMLElement>).nativeElement.tagName === 'BUTTON';
  readonly type = input<'button' | 'submit' | 'reset'>('button');
  readonly variant = input<'primary' | 'secondary' | 'danger' | 'quiet'>('secondary');
  readonly layout = input<'inline' | 'stack'>('inline');
  protected readonly classes = computed(() => {
    // Quiet bleeds 8px on hover only, so the rest layout is unchanged while the hover
    // background gets breathing room; -mx-2 keeps the text at the same offset.
    const inline =
      this.variant() === 'quiet' ? 'min-w-11 border-x-0 px-0 hover:-mx-2 hover:px-2' : 'px-5';
    const layout =
      this.layout() === 'stack'
        ? 'min-w-0 flex-col items-start justify-start rounded-xl px-4 py-3 text-left whitespace-normal'
        : `items-center justify-center rounded-full py-2.5 ${inline}`;
    return `inline-flex min-h-11 gap-2 border text-sm font-semibold no-underline gf-btn-motion disabled:cursor-not-allowed aria-busy:cursor-wait! disabled:opacity-50 ${focus} ${layout} ${
      {
        primary:
          'border-brand-700 bg-brand-700 text-white shadow-card hover:border-brand-800 hover:bg-brand-800 hover:shadow-card-hover active:border-brand-800 active:bg-brand-800 print:shadow-none',
        secondary:
          'border-line bg-surface text-ink hover:border-line-strong hover:bg-subtle hover:shadow-card active:border-line-strong active:bg-subtle print:shadow-none',
        danger: 'border-danger bg-danger-soft text-danger hover:bg-danger/15 active:bg-danger/20',
        quiet: 'border-transparent bg-transparent text-brand-700 hover:bg-subtle active:bg-subtle',
      }[this.variant()]
    }`;
  });
}

@Directive({
  selector: 'input[gfField], select[gfField], textarea[gfField]',
  host: {
    // line-strong: a control boundary needs 3:1 (WCAG 1.4.11); 16px text avoids the iOS zoom on focus.
    class: `min-h-11 w-full rounded-md border border-line-strong bg-surface px-3.5 py-2.5 text-base font-normal text-ink gf-field-motion hover:border-brand-500 read-only:bg-subtle/60 disabled:cursor-not-allowed disabled:opacity-50 aria-invalid:border-danger aria-invalid:focus-visible:outline-danger ${focus}`,
  },
})
export class UiField {}

@Directive({
  selector: '[gfCard]',
  host: {
    class:
      'min-w-0 rounded-xl border border-line bg-surface text-ink shadow-card print:shadow-none',
  },
})
export class UiCard {}

@Component({
  selector: 'gf-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'inline-flex w-fit' },
  template: `<span [class]="classes()"><ng-content /></span>`,
})
export class UiBadge {
  readonly tone = input<'neutral' | 'success' | 'warning' | 'danger' | 'info'>('neutral');
  protected readonly classes = computed(
    () =>
      `inline-flex items-center rounded-full px-2.5 py-0.5 text-xs font-medium ${
        {
          neutral: 'bg-subtle text-ink',
          success: 'bg-success-soft text-success',
          warning: 'bg-warning-soft text-warning',
          danger: 'bg-danger-soft text-danger',
          info: 'bg-info-soft text-info',
        }[this.tone()]
      }`,
  );
}

@Component({
  selector: 'gf-empty-state',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block p-6 text-center text-sm text-muted' },
  template: `<p class="m-0 font-semibold text-ink">{{ title() }}</p>
    @if (description()) {
      <p class="mt-2 mb-0">{{ description() }}</p>
    }
    <ng-content />`,
})
export class UiEmptyState {
  readonly title = input.required<string>();
  readonly description = input<string>();
}

@Component({
  selector: 'gf-alert',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `<div [attr.role]="tone() === 'danger' ? 'alert' : 'status'" [class]="classes()">
    <ng-content />
  </div>`,
})
export class UiAlert {
  readonly tone = input<'info' | 'success' | 'warning' | 'danger'>('info');
  protected readonly classes = computed(
    () =>
      `rounded-md border px-4 py-3 text-sm ${
        {
          info: 'border-info/30 bg-info-soft text-info',
          success: 'border-success/30 bg-success-soft text-success',
          warning: 'border-warning/35 bg-warning-soft text-warning',
          danger: 'border-danger/35 bg-danger-soft text-danger',
        }[this.tone()]
      }`,
  );
}

@Directive({
  selector: 'table[gfTable]',
  host: {
    class:
      'w-full border-collapse text-left text-sm text-ink [&_th]:border-b [&_th]:border-line [&_th]:bg-subtle/70 [&_th]:px-3 [&_th]:py-2.5 [&_th]:text-xs [&_th]:font-semibold [&_th]:text-muted [&_td]:border-b [&_td]:border-line [&_td]:p-3 [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr]:transition-colors [&_tbody_tr]:duration-150 [&_tbody_tr:hover]:bg-subtle/50 [&_tbody_tr:focus-within]:bg-subtle/50',
  },
})
export class UiTable {}

@Directive({ selector: '[gfGrid]', host: { class: 'grid min-w-0' } })
export class UiGrid {}

const skeletonWidths = {
  full: 'w-full',
  'three-quarters': 'w-3/4',
  half: 'w-1/2',
  quarter: 'w-1/4',
} as const;

/**
 * Loading placeholder; always hidden from assistive technology, so the caller supplies the status text.
 *
 *   <p class="sr-only" role="status">A carregar.</p>
 *   <gf-skeleton width="half" />
 *   <gf-skeleton shape="circle" />
 */
@Component({
  selector: 'gf-skeleton',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block', 'aria-hidden': 'true' },
  template: `<span [class]="classes()"></span>`,
})
export class UiSkeleton {
  readonly shape = input<'line' | 'block' | 'circle'>('line');
  readonly width = input<keyof typeof skeletonWidths>('full');
  protected readonly classes = computed(() => {
    const shape =
      this.shape() === 'circle'
        ? 'h-10 w-10 rounded-full'
        : this.shape() === 'block'
          ? `h-24 rounded-xl ${skeletonWidths[this.width()]}`
          : `h-4 rounded-sm ${skeletonWidths[this.width()]}`;
    return `block animate-pulse bg-line/70 motion-reduce:animate-none ${shape}`;
  });
}

import { PasswordField } from './password-field';

export { PasswordField };

export const UI_PRIMITIVES = [
  UiButton,
  UiField,
  UiCard,
  UiBadge,
  UiEmptyState,
  UiAlert,
  UiTable,
  UiGrid,
  UiSkeleton,
  PasswordField,
] as const;
