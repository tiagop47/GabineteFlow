import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * Page title, optional one-line description and the view's single primary action (docs/UI-GUIDELINES.md §4).
 *
 *   <gf-page-header title="Pacientes" description="Contactos e marcações.">
 *     <button actions gfButton variant="primary" type="button">Novo paciente</button>
 *   </gf-page-header>
 */
@Component({
  selector: 'gf-page-header',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'mb-5 flex flex-col gap-4 md:mb-6 md:flex-row md:items-end md:justify-between' },
  template: `
    <div class="min-w-0">
      <div class="flex flex-wrap items-center gap-x-3 gap-y-1">
        <h1 class="m-0 text-2xl font-semibold tracking-tight text-ink md:text-3xl">
          {{ title() }}
        </h1>
        <ng-content select="[title-meta]" />
      </div>
      @if (description()) {
        <p class="mt-1 mb-0 text-sm text-muted">{{ description() }}</p>
      }
    </div>
    <div class="flex flex-wrap items-center gap-2 empty:hidden md:shrink-0 max-md:[&>*]:w-full">
      <ng-content select="[actions]" />
    </div>
  `,
})
export class PageHeader {
  readonly title = input.required<string>();
  readonly description = input<string>();
}
