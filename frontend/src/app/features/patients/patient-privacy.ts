import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { errorMessage } from '../../core/errors';
import { Patient } from '../../core/models';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';

interface CommunicationPreferences {
  transactionalSmsAllowed: boolean;
  transactionalEmailAllowed: boolean;
  promotionalSmsConsent: boolean;
  promotionalEmailConsent: boolean;
  birthdaySmsAllowed: boolean;
  updatedAt: string | null;
  updatedBy: string | null;
  version: number;
}

/** GDPR rights of the patient (Admin): export everything held, or anonymize the identity.
 * Clinical and financial records stay, as the law requires, without an identifiable owner. */
@Component({
  selector: 'gf-patient-privacy',
  imports: [...UI_PRIMITIVES, FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      gfCard
      class="mt-6 flex flex-col gap-3 p-4"
      aria-labelledby="communications-preferences-title"
    >
      <h2 id="communications-preferences-title" class="m-0 text-sm font-semibold">
        Preferências de comunicação
      </h2>
      <p class="m-0 text-sm text-muted">
        Aplicam-se a todos os gabinetes desta organização. Por omissão, o paciente recebe os avisos
        sobre consultas: desmarque se recusar. Guardar preferências não envia mensagens.
      </p>
      <div>
        <button gfButton variant="secondary" [disabled]="busy()" (click)="loadPreferences()">
          Consultar preferências
        </button>
      </div>
      @if (preferences(); as prefs) {
        <form class="flex flex-col gap-3" (ngSubmit)="savePreferences()">
          <fieldset class="flex flex-col gap-2" [disabled]="busy() || !patient().active">
            <legend class="text-sm font-semibold">Consultas, lembretes e aniversário</legend>
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="transactionalSms"
                [(ngModel)]="prefs.transactionalSmsAllowed"
              />
              Permitir SMS sobre consultas</label
            >
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="transactionalEmail"
                [(ngModel)]="prefs.transactionalEmailAllowed"
              />
              Permitir email sobre consultas</label
            >
            <label class="flex items-center gap-2 text-sm"
              ><input type="checkbox" name="birthdaySms" [(ngModel)]="prefs.birthdaySmsAllowed" />
              Permitir SMS de aniversário</label
            >
          </fieldset>
          <fieldset class="flex flex-col gap-2" [disabled]="busy() || !patient().active">
            <legend class="text-sm font-semibold">Campanhas promocionais</legend>
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="promotionalSms"
                [(ngModel)]="prefs.promotionalSmsConsent"
              />
              Consentimento para campanhas por SMS</label
            >
            <label class="flex items-center gap-2 text-sm"
              ><input
                type="checkbox"
                name="promotionalEmail"
                [(ngModel)]="prefs.promotionalEmailConsent"
              />
              Consentimento para campanhas por email</label
            >
          </fieldset>
          <p class="m-0 text-sm text-muted">
            O consentimento promocional é independente dos avisos sobre consultas e pode ser
            retirado em qualquer altura.
          </p>
          <div>
            <button gfButton type="submit" [disabled]="busy() || !patient().active">
              Guardar preferências
            </button>
          </div>
        </form>
      }
      @if (preferencesSaved()) {
        <gf-alert>Preferências guardadas.</gf-alert>
      }
    </section>
    <section gfCard class="mt-6 flex flex-col gap-3 p-4" aria-labelledby="privacy-title">
      <h2 id="privacy-title" class="m-0 text-sm font-semibold">Dados pessoais (RGPD)</h2>
      <p class="m-0 text-sm text-muted">
        Exportar reúne os dados disponíveis para o seu acesso. Anonimizar remove os dados da ficha e
        as cópias nas mensagens. O histórico clínico e financeiro é conservado; dados pessoais
        escritos em notas e cópias de segurança anteriores exigem revisão própria.
      </p>
      <div class="flex flex-wrap gap-2">
        <button gfButton variant="secondary" [disabled]="busy()" (click)="export()">
          Exportar dados
        </button>
        @if (patient().active) {
          <button
            gfButton
            variant="danger"
            [disabled]="busy()"
            (click)="confirming.set(!confirming())"
          >
            Anonimizar paciente
          </button>
        }
      </div>
      @if (confirming()) {
        <label class="flex flex-col gap-1 text-sm font-medium">
          Escreva «{{ patient().name }}» para confirmar. Não é reversível.
          <input gfField #confirm autocomplete="off" />
        </label>
        <div>
          <button gfButton variant="danger" [disabled]="busy()" (click)="anonymize(confirm.value)">
            Confirmar anonimização
          </button>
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
  readonly anonymized = output<string>();
  protected readonly busy = signal(false);
  protected readonly confirming = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly preferences = signal<CommunicationPreferences | null>(null);
  protected readonly preferencesSaved = signal(false);

  protected async loadPreferences(): Promise<void> {
    await this.run(async () => {
      this.preferencesSaved.set(false);
      const preferences = await firstValueFrom(
        this.http.get<CommunicationPreferences>(
          `/api/patients/${this.patient().id}/communication-preferences`,
        ),
      );
      this.preferences.set(preferences);
    });
  }

  protected async savePreferences(): Promise<void> {
    const preferences = this.preferences();
    if (!preferences || !this.patient().active) return;
    await this.run(async () => {
      this.preferencesSaved.set(false);
      const saved = await firstValueFrom(
        this.http.put<CommunicationPreferences>(
          `/api/patients/${this.patient().id}/communication-preferences`,
          {
            transactionalSmsAllowed: preferences.transactionalSmsAllowed,
            transactionalEmailAllowed: preferences.transactionalEmailAllowed,
            promotionalSmsConsent: preferences.promotionalSmsConsent,
            promotionalEmailConsent: preferences.promotionalEmailConsent,
            birthdaySmsAllowed: preferences.birthdaySmsAllowed,
            version: preferences.version,
          },
        ),
      );
      this.preferences.set(saved);
      this.preferencesSaved.set(true);
      this.changed.emit();
    });
  }

  protected async export(): Promise<void> {
    await this.run(async () => {
      const blob = await firstValueFrom(
        this.http.get(`/api/patients/${this.patient().id}/export`, { responseType: 'blob' }),
      );
      const url = URL.createObjectURL(blob);
      const link = Object.assign(document.createElement('a'), {
        href: url,
        download: `paciente-${this.patient().id}.json`,
      });
      link.click();
      URL.revokeObjectURL(url);
    });
  }

  protected async anonymize(confirmName: string): Promise<void> {
    await this.run(async () => {
      const patient = this.patient();
      await firstValueFrom(
        this.http.post(`/api/patients/${patient.id}/anonymize`, {
          confirmName,
          version: patient.version ?? 1,
        }),
      );
      this.confirming.set(false);
      this.preferences.set(null);
      this.preferencesSaved.set(false);
      this.anonymized.emit(patient.id);
    });
  }

  private async run(action: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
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
