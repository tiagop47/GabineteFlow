import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { dateLabel, localDate, timeLabel } from '../../core/clinic-time';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { SignedDocumentCopy } from './signing-api';
import { STROKE_COORD_MAX, strokesToSvgPaths } from './signing-canvas';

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
      <div class="no-print flex flex-wrap items-center justify-between gap-3">
        <div>
          <h3 class="m-0 text-lg font-semibold text-ink">Cópia do documento assinado</h3>
          <p class="mt-1 mb-0 text-sm text-muted">
            Pode consultar a cópia em texto abaixo ou guardar/imprimir em formato PDF (A4).
          </p>
        </div>
        <button gfButton variant="secondary" type="button" class="min-h-11" (click)="printCopy()">
          Imprimir / Guardar PDF
        </button>
      </div>

      <section gfCard class="signed-copy-sheet flex flex-col gap-5 p-4 md:p-6">
        <p class="print-only m-0 text-xs text-muted">
          Cópia oficial para arquivo — documento assinado eletronicamente no GabineteFlow.
        </p>
        <header class="border-b border-line pb-4">
          @if (copy().clinicName) {
            <p class="m-0 text-xs font-medium tracking-wide text-muted uppercase">
              {{ copy().clinicName }}
            </p>
          }
          <h2 class="mt-1 mb-0 text-xl font-semibold text-ink">
            {{ copy().documentTitle }}
          </h2>
          <p class="mt-1 mb-0 text-sm text-muted">
            Assinado em
            <span class="font-medium text-ink tabular-nums">{{ formattedSignedAt() }}</span>
          </p>
        </header>

        <div class="signed-copy-body text-base leading-relaxed whitespace-pre-wrap text-ink">
          {{ copy().documentText }}
        </div>

        @if (optionEntries().length > 0) {
          <section
            class="rounded-md border border-line bg-subtle p-4"
            aria-label="Opções escolhidas"
          >
            <h3 class="m-0 text-sm font-semibold text-ink">Opções de consentimento escolhidas</h3>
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
          class="grid gap-4 border-t border-line pt-4 md:grid-cols-2"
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
            @if (copy().witnessName) {
              <div>
                <span class="block text-xs text-muted">Testemunha</span>
                <span class="text-ink">{{ copy().witnessName }}</span>
              </div>
            }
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
    .print-only {
      display: none;
    }
    .signed-copy-signature {
      height: 7.5rem;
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
      .signed-copy-signature {
        break-inside: avoid;
      }
    }
  `,
})
export class SignedDocumentCopyView {
  readonly copy = input.required<SignedDocumentCopy>();
  readonly timeZone = input<string>('Europe/Lisbon');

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

  protected printCopy(): void {
    if (typeof window !== 'undefined' && typeof window.print === 'function') {
      window.print();
    }
  }
}
