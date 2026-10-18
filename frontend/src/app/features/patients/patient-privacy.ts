import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

/** GDPR rights of the patient (Admin): export everything held, or anonymize the identity.
 * Clinical and financial records stay, as the law requires, without an identifiable owner. */
@Component({
  selector: 'gf-patient-privacy',
  imports: [...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section gfCard class="mt-6 flex flex-col gap-3 p-4" aria-labelledby="privacy-title">
      <h2 id="privacy-title" class="m-0 text-sm font-semibold">Dados pessoais (RGPD)</h2>
      <p class="m-0 text-sm text-muted">Exportar entrega ao paciente tudo o que o gabinete guarda. Anonimizar apaga nome e contactos; os registos clínicos e financeiros ficam, sem identificação.</p>
      <div class="flex flex-wrap gap-2">
        <button gfButton variant="secondary" [disabled]="busy()" (click)="export()">Exportar dados</button>
        @if (patient().active) {
          <button gfButton variant="danger" [disabled]="busy()" (click)="confirming.set(!confirming())">Anonimizar paciente</button>
        }
      </div>
      @if (confirming()) {
        <label class="flex flex-col gap-1 text-sm font-medium">
          Escreva «{{ patient().name }}» para confirmar. Não é reversível.
          <input gfField #confirm autocomplete="off" />
        </label>
        <div>
          <button gfButton variant="danger" [disabled]="busy()" (click)="anonymize(confirm.value)">Confirmar anonimização</button>
        </div>
      }
      @if (error()) {
        <gf-alert tone="danger">{{ error() }}</gf-alert>
      }
    </section>
  `,
})
export class PatientPrivacy {
  private readonly http = inject(HttpClient);
  readonly patient = input.required<Patient>();
  readonly changed = output<void>();
  protected readonly busy = signal(false);
  protected readonly confirming = signal(false);
  protected readonly error = signal<string | null>(null);

  protected async export(): Promise<void> {
    await this.run(async () => {
      const blob = await firstValueFrom(this.http.get(`/api/patients/${this.patient().id}/export`, { responseType: 'blob' }));
      const url = URL.createObjectURL(blob);
      const link = Object.assign(document.createElement('a'), { href: url, download: `paciente-${this.patient().id}.json` });
      link.click();
      URL.revokeObjectURL(url);
    });
  }

  protected async anonymize(confirmName: string): Promise<void> {
    await this.run(async () => {
      await firstValueFrom(this.http.post(`/api/patients/${this.patient().id}/anonymize`, { confirmName, version: this.patient().version ?? 1 }));
      this.confirming.set(false);
      this.changed.emit();
    });
  }

  private async run(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await action();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
