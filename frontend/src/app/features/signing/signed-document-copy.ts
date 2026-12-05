import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  computed,
  inject,
  input,
  viewChild,
} from '@angular/core';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { SignedDocumentCopy } from './signing-api';
import { STROKE_COORD_MAX, strokesToSvgPaths } from './signing-canvas';

/** While set on <html>, printing shows only the signed copy (see styles.css). */
export const PRINT_ISOLATION_CLASS = 'gf-print-isolated';

const OPTION_LABELS: Record<string, string> = {
  promotionalSms: 'Comunicações promocionais por SMS',
  promotionalEmail: 'Comunicações promocionais por email',
};

@Component({
  selector: 'gf-signed-document-copy',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <article class="signed-copy flex flex-col gap-5" aria-label="Cópia do documento assinado">
      <div class="flex flex-wrap items-center justify-between gap-3 print:hidden!">
        <div>
          <h2 class="m-0 text-lg font-semibold text-ink">Cópia do documento assinado</h2>
          <p class="mt-1 mb-0 text-sm text-muted">
            Pode consultar a cópia em texto abaixo ou guardar/imprimir em formato PDF (A4).
          </p>
        </div>
        <button gfButton variant="secondary" type="button" class="min-h-11" (click)="printCopy()">
          Imprimir / Guardar PDF
        </button>
      </div>

      <section #sheet gfCard class="signed-copy-sheet flex flex-col gap-5 p-4 md:p-6">
        <p class="m-0 hidden text-xs text-muted print:block!">
          Cópia oficial para arquivo — documento assinado eletronicamente no GabineteFlow.
        </p>
        <header class="border-b border-line pb-4">
          @if (copy().clinicName) {
            <p class="m-0 text-xs font-medium tracking-wide text-muted uppercase">
              {{ copy().clinicName }}
            </p>
          }
          <h3 class="mt-1 mb-0 text-xl font-semibold text-ink">
            {{ copy().title }}
          </h3>
          <p class="mt-1 mb-0 text-sm text-muted">
            Assinado em
            <span class="font-medium text-ink tabular-nums">{{ formattedSignedAt() }}</span>
          </p>
        </header>

        <!-- textContent keeps the exact signed text without template indentation. -->
        <div
          class="signed-copy-body text-base leading-relaxed whitespace-pre-wrap text-ink"
          [textContent]="copy().documentText"
        ></div>

        @if (optionEntries().length > 0) {
          <section
            class="rounded-md border border-line bg-subtle p-4"
            aria-label="Opções escolhidas"
          >
            <h4 class="m-0 text-sm font-semibold text-ink">Opções de consentimento escolhidas</h4>
            <dl class="mt-3 mb-0 grid gap-2 text-sm">
              @for (item of optionEntries(); track item.key) {
                <div
                  class="flex flex-wrap items-center justify-between gap-2 border-b border-line pb-2 last:border-b-0 last:pb-0"
                >
                  <dt class="text-ink">{{ item.label }}</dt>
                  <dd class="m-0 font-semibold text-ink">
                    {{ item.value ? 'Sim' : 'Não' }}
                  </dd>
                </div>
              }
            </dl>
          </section>
        }

        <section
          class="signed-copy-proof grid gap-4 border-t border-line pt-4"
          aria-label="Prova de assinatura"
        >
          <div class="flex flex-col gap-2 text-sm">
            <div>
              <span class="block text-xs text-muted">Signatário</span>
              <strong class="text-base text-ink">{{ copy().signerName }}</strong>
            </div>
            <div>
              <span class="block text-xs text-muted">Data e hora da assinatura</span>
              <span class="text-ink tabular-nums">{{ formattedSignedAt() }}</span>
            </div>
          </div>

          <div class="flex flex-col gap-1">
            <span class="text-xs text-muted">Assinatura recolhida</span>
            <div class="signed-copy-signature rounded-md border border-line bg-surface p-2">
              @if (svgPaths().length > 0) {
                <svg
                  class="signed-copy-svg block h-full w-full text-ink"
                  [attr.viewBox]="viewBox"
                  preserveAspectRatio="none"
                  role="img"
                  aria-label="Imagem da assinatura desenhada"
                >
                  @for (d of svgPaths(); track $index) {
                    <path
                      [attr.d]="d"
                      fill="none"
                      stroke="currentColor"
                      stroke-width="2.5"
                      stroke-linecap="round"
                      stroke-linejoin="round"
                      vector-effect="non-scaling-stroke"
                    />
                  }
                </svg>
              } @else {
                <p class="m-0 py-6 text-center text-xs text-muted">Sem traço registado.</p>
              }
            </div>
          </div>
        </section>

        <footer class="border-t border-line pt-3 text-xs text-muted">
          <span class="block font-medium text-ink">Integridade do documento (SHA-256)</span>
          <code class="mt-1 block text-xs break-all text-muted">{{ copy().documentSha256 }}</code>
        </footer>
      </section>
    </article>
  `,
  styles: `
    /* The pad on the reception tablet is about three times wider than tall. */
    .signed-copy-signature {
      width: 100%;
      max-width: 28rem;
      aspect-ratio: 3 / 1;
    }
    @page {
      size: A4;
      margin: 16mm;
    }
    @media print {
      .signed-copy-sheet {
        border: none;
        padding: 0;
        background: var(--color-surface);
      }
      .signed-copy-sheet {
        box-shadow: none;
        border-radius: 0;
      }
      .signed-copy-proof,
      .signed-copy-signature {
        break-inside: avoid;
      }
    }
  `,
})
export class SignedDocumentCopyView {
  readonly copy = input.required<SignedDocumentCopy>();
  readonly timeZone = input<string>('Europe/Lisbon');

  private readonly document = inject(DOCUMENT);
  private readonly sheet = viewChild.required<ElementRef<HTMLElement>>('sheet');

  protected readonly viewBox = `0 0 ${STROKE_COORD_MAX} ${STROKE_COORD_MAX}`;

  protected readonly svgPaths = computed(() => strokesToSvgPaths(this.copy().strokes ?? []));

  protected readonly optionEntries = computed(() => {
    const options = this.copy().options ?? {};
    return Object.entries(options).map(([key, value]) => ({
      key,
      label: OPTION_LABELS[key] ?? key,
      value: Boolean(value),
    }));
  });

  protected readonly formattedSignedAt = computed(() => {
    const raw = this.copy().signedAtUtc;
    if (!raw) return '—';
    try {
      const tz = this.timeZone();
      return `${dateLabel(localDate(raw, tz), true)} às ${timeLabel(raw, tz)}`;
    } catch {
      return raw;
    }
  });

  constructor() {
    // While a copy is open, any print (button, Ctrl+P or browser menu) hides the rest of the
    // app, so the client record behind the dialog never reaches the paper. If a browser skips
    // `beforeprint`, the output is blank rather than the record.
    const doc = this.document;
    const win = doc.defaultView;
    const prepare = () => this.preparePrintSheet();
    const release = () => this.removePrintSheet();
    doc.documentElement.classList.add(PRINT_ISOLATION_CLASS);
    win?.addEventListener('beforeprint', prepare);
    win?.addEventListener('afterprint', release);
    inject(DestroyRef).onDestroy(() => {
      win?.removeEventListener('beforeprint', prepare);
      win?.removeEventListener('afterprint', release);
      release();
      doc.documentElement.classList.remove(PRINT_ISOLATION_CLASS);
    });
  }

  protected printCopy(): void {
    const win = this.document.defaultView;
    if (!win || typeof win.print !== 'function') return;
    this.preparePrintSheet();
    win.print();
  }

  /** Prints a detached copy of the sheet only; it stays hidden on screen. */
  private preparePrintSheet(): void {
    this.removePrintSheet();
    const root = this.document.createElement('div');
    root.className = 'gf-print-root';
    root.appendChild(this.sheet().nativeElement.cloneNode(true));
    this.document.body.appendChild(root);
  }

  private removePrintSheet(): void {
    this.document.querySelectorAll('.gf-print-root').forEach((node) => node.remove());
  }
}
