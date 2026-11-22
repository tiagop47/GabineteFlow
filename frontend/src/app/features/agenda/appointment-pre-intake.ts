import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { Session } from '../../core/auth';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

let nextPreIntakeId = 0;

export interface ClinicalPreIntakeView {
  id: string;
  appointmentId: string;
  patientId: string;
  mainReason: string;
  allergiesOrContraindications: string | null;
  currentMedicationOrConditions: string | null;
  additionalNotes: string | null;
  consentAcceptedAtUtc: string;
  consentVersion: string;
  submittedAtUtc: string;
  updatedAtUtc: string;
}

type PreIntakeField = { label: string; value: string };

/**
 * Leitura clínica da pré-ficha submetida pelo cliente para esta consulta.
 * Nunca é montado para Receção; 204/403/404 ocultam silenciosamente sem vazar existência.
 */
@Component({
  selector: 'gf-appointment-pre-intake',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (view(); as preIntake) {
      <section gfCard class="mt-4 p-4 text-sm" [attr.aria-labelledby]="headingId" data-pre-intake>
        <div class="flex flex-wrap items-start justify-between gap-2">
          <div class="min-w-0">
            <h4 [attr.id]="headingId" class="m-0 text-sm font-semibold text-ink">
              Pré-ficha preenchida pelo cliente
            </h4>
            <p class="m-0 mt-1 text-xs text-muted">Atualizada {{ updatedAtLabel() }}</p>
          </div>
          <gf-badge tone="info">Consentimento Art. 9.º registado</gf-badge>
        </div>

        <dl class="m-0 mt-3 flex flex-col gap-3">
          @for (field of filledFields(); track field.label) {
            <div>
              <dt class="font-semibold text-ink">{{ field.label }}</dt>
              <dd class="m-0 mt-1 whitespace-pre-wrap text-ink">{{ field.value }}</dd>
            </div>
          }
        </dl>

        <div class="mt-4 flex flex-wrap items-center gap-3">
          <button
            gfButton
            variant="secondary"
            type="button"
            data-copy-pre-intake
            (click)="copyToClipboard()"
          >
            Copiar texto para nota clínica
          </button>
          <p
            class="m-0 text-sm"
            [class.text-success]="copyFeedback() && !copyError()"
            [class.text-danger]="copyFeedback() && copyError()"
            role="status"
          >
            {{ copyFeedback() }}
          </p>
        </div>
      </section>
    }
  `,
})
export class AppointmentPreIntake {
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly hostRef = inject(ElementRef<HTMLElement>);

  readonly appointmentId = input.required<string>();
  protected readonly headingId = `pre-intake-title-${++nextPreIntakeId}`;
  protected readonly view = signal<ClinicalPreIntakeView | null>(null);
  protected readonly copyFeedback = signal('');
  protected readonly copyError = signal(false);
  private copyFeedbackTimer: ReturnType<typeof setTimeout> | null = null;

  protected readonly updatedAtLabel = computed(() => {
    const current = this.view();
    if (!current) return '';
    return new Intl.DateTimeFormat('pt-PT', {
      dateStyle: 'short',
      timeStyle: 'short',
      timeZone: this.session.timeZone(),
    }).format(new Date(current.updatedAtUtc));
  });

  protected readonly filledFields = computed<PreIntakeField[]>(() => {
    const current = this.view();
    if (!current) return [];
    const fields: PreIntakeField[] = [
      { label: 'Motivo principal', value: current.mainReason },
      {
        label: 'Alergias ou contraindicações',
        value: current.allergiesOrContraindications ?? '',
      },
      {
        label: 'Medicação atual ou condições',
        value: current.currentMedicationOrConditions ?? '',
      },
      { label: 'Observações adicionais', value: current.additionalNotes ?? '' },
    ];
    return fields.filter((field) => field.value.trim().length > 0);
  });

  constructor() {
    effect((onCleanup) => {
      const appointmentId = this.appointmentId();
      this.view.set(null);
      this.copyFeedback.set('');
      this.copyError.set(false);
      const sub = this.http
        .get<ClinicalPreIntakeView>(`/api/appointments/${appointmentId}/pre-intake`, {
          observe: 'response',
        })
        .subscribe({
          next: (response) => {
            if (response.status === 204 || !response.body) {
              this.view.set(null);
              return;
            }
            this.view.set(response.body);
          },
          error: (error: unknown) => {
            if (error instanceof HttpErrorResponse && [403, 404].includes(error.status)) {
              this.view.set(null);
              return;
            }
            // Sem vazar existência/ruído: falhas inesperadas não renderizam dados clínicos.
            this.view.set(null);
          },
        });
      onCleanup(() => {
        sub.unsubscribe();
        if (this.copyFeedbackTimer) {
          clearTimeout(this.copyFeedbackTimer);
          this.copyFeedbackTimer = null;
        }
      });
    });
  }

  protected async copyToClipboard(): Promise<void> {
    const current = this.view();
    if (!current) return;
    const text = this.clipboardText(current);
    if (this.copyFeedbackTimer) {
      clearTimeout(this.copyFeedbackTimer);
      this.copyFeedbackTimer = null;
    }
    try {
      await this.writeClipboard(text);
      this.copyError.set(false);
      this.copyFeedback.set('Pré-ficha copiada para a área de transferência.');
      this.copyFeedbackTimer = setTimeout(() => {
        this.copyFeedback.set('');
        this.copyError.set(false);
        this.copyFeedbackTimer = null;
      }, 4000);
    } catch {
      this.copyError.set(true);
      this.copyFeedback.set(
        'Não foi possível copiar automaticamente. Selecione e copie o texto manualmente.',
      );
    }
  }

  private async writeClipboard(text: string): Promise<void> {
    const clipboard = navigator.clipboard;
    if (clipboard?.writeText) {
      try {
        await clipboard.writeText(text);
        return;
      } catch {
        // fallback below
      }
    }
    this.fallbackCopy(text);
  }

  private fallbackCopy(text: string): void {
    const host = this.hostRef.nativeElement;
    const textarea = host.ownerDocument.createElement('textarea');
    textarea.value = text;
    textarea.setAttribute('readonly', '');
    textarea.style.position = 'fixed';
    textarea.style.opacity = '0';
    textarea.style.left = '-9999px';
    host.appendChild(textarea);
    try {
      textarea.select();
      textarea.setSelectionRange(0, text.length);
      const ok = host.ownerDocument.execCommand('copy');
      if (!ok) throw new Error('copy-failed');
    } finally {
      textarea.remove();
    }
  }

  private clipboardText(view: ClinicalPreIntakeView): string {
    const lines = [
      'Pré-ficha preenchida pelo cliente',
      `Atualizada: ${this.updatedAtLabel()}`,
      `Consentimento Art. 9.º: registado (${view.consentVersion})`,
      '',
    ];
    for (const field of this.filledFields()) {
      lines.push(`${field.label}:`, field.value, '');
    }
    return lines.join('\n').trimEnd();
  }
}
