import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnInit,
  signal,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { Practitioner, Service } from '../../core/models';
import { AvailabilityEditor } from '../availability/availability-editor';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingApi, OnlineBookingReadiness } from './online-booking-api';
import { OnlineBookingPhotoEditor } from './online-booking-photo-editor';

/** Clinic configuration of the public booking page (/marcacao-online, Admin). */
@Component({
  selector: 'gf-online-booking-settings',
  imports: [
    ReactiveFormsModule,
    PageHeader,
    AvailabilityEditor,
    OnlineBookingPhotoEditor,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="mx-auto max-w-6xl space-y-6">
      <gf-page-header
        title="Marcação online"
        description="Página pública onde os pacientes pedem marcação. Os pedidos expiram em 24 horas e só reservam horário após aprovação da receção."
      />
      @if (loading()) {
        <p class="text-sm text-muted" role="status">A carregar…</p>
      } @else {
        <section gfCard class="flex flex-col gap-4 p-5 md:p-6" aria-labelledby="online-team-title">
          <h2 id="online-team-title" class="m-0 text-lg font-semibold">
            Equipa e horários para marcação online
          </h2>
          @if (readiness(); as status) {
            @if (!status.bookablePractitioners.length) {
              <gf-alert tone="warning"
                >A página não tem profissionais disponíveis para marcação online. Configure o
                horário de pelo menos um funcionário abaixo. As marcações manuais continuam a
                permitir horas extra.</gf-alert
              >
            } @else {
              <p class="m-0 text-sm text-muted">
                {{ status.bookablePractitioners.length }} profissional(is) com disponibilidade
                configurada. As vagas dependem também das consultas, ausências e duração do serviço.
              </p>
            }
            <div class="flex flex-wrap gap-2">
              @for (person of status.bookablePractitioners; track person.id) {
                <button gfButton (click)="editHours(person)">
                  {{ person.name }} · Editar horário
                </button>
                <button gfButton (click)="photoPerson.set(person)">
                  {{ person.name }} · Fotografia pública
                </button>
              }
              @for (person of status.unavailablePractitioners; track person.id) {
                <button gfButton (click)="editHours(person)">
                  {{ person.name }} · Configurar disponibilidade
                </button>
                <button gfButton (click)="photoPerson.set(person)">
                  {{ person.name }} · Fotografia pública
                </button>
              }
            </div>
            @if (!status.bookablePractitioners.length && !status.unavailablePractitioners.length) {
              <p class="m-0 text-sm text-muted">
                Ainda não há perfis de agenda ativos neste gabinete. Crie ou associe um funcionário
                em Funcionários.
              </p>
            }
          } @else {
            <gf-alert tone="warning"
              >Não foi possível verificar a equipa. Atualize antes de ativar a página.</gf-alert
            >
            <button gfButton (click)="refreshReadiness()">Verificar disponibilidade</button>
          }
          @if (editing(); as person) {
            <p class="m-0 text-sm text-muted">
              Defina os intervalos que pretende abrir ao público e ative «Usar este horário nas
              sugestões de vagas».
            </p>
            <gf-availability-editor
              [practitioner]="person"
              (saved)="refreshReadiness()"
              (closed)="editing.set(null); refreshReadiness()"
            />
          }
        </section>
        @if (photoPerson(); as person) {
          <gf-online-booking-photo-editor
            [person]="person"
            (closed)="photoPerson.set(null)"
            (saved)="refreshReadiness()"
          />
        }
        <form
          [formGroup]="form"
          (ngSubmit)="save()"
          class="grid grid-cols-1 items-start gap-6 md:grid-cols-12"
        >
          <!-- Coluna Principal (Esquerda - 7 colunas) -->
          <div class="flex min-w-0 flex-col gap-5 md:col-span-7">
            <div gfCard class="flex flex-col gap-5 p-5 md:p-6">
              <label
                class="flex cursor-pointer flex-row items-center gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
              >
                <input
                  type="checkbox"
                  formControlName="enabled"
                  class="size-5 shrink-0 accent-brand-700"
                />
                <div class="flex flex-col">
                  <span class="text-sm font-semibold text-ink">Página de marcação ativa</span>
                  <span class="text-xs font-normal text-muted"
                    >Permitir que os pacientes peçam marcações através do link público</span
                  >
                </div>
              </label>

              <label class="flex flex-col gap-1 text-sm font-medium">
                Endereço da página
                <span class="flex flex-col items-stretch gap-2 sm:flex-row sm:items-center">
                  <span class="font-mono text-xs break-all text-muted">{{ origin }}/marcar/</span>
                  <input
                    gfField
                    class="min-w-0"
                    formControlName="slug"
                    autocomplete="off"
                    aria-describedby="slug-help"
                    placeholder="nome-da-clinica"
                  />
                </span>
                <span id="slug-help" class="text-xs font-normal text-muted"
                  >Letras minúsculas, números e hífenes. Use este link no site, no perfil Google e
                  no Instagram.</span
                >
              </label>
              @if (publicUrl(); as url) {
                <div
                  class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-line bg-subtle p-3 font-mono text-xs"
                >
                  <a
                    [href]="url"
                    target="_blank"
                    rel="noopener"
                    class="max-w-md truncate font-semibold text-ink underline"
                    >{{ url }}</a
                  >
                  <button gfButton variant="secondary" type="button" (click)="copy(url)">
                    {{ copied() ? 'Copiado!' : 'Copiar link' }}
                  </button>
                </div>
              }

              <div class="grid gap-4 sm:grid-cols-2">
                <label class="flex flex-col gap-1 text-sm font-medium">
                  Antecedência mínima (horas)
                  <input gfField type="number" min="0" max="168" formControlName="minNoticeHours" />
                  <span class="text-xs font-normal text-muted">Tempo mínimo antes da consulta</span>
                </label>
                <label class="flex flex-col gap-1 text-sm font-medium">
                  Marcação até (dias)
                  <input gfField type="number" min="1" max="180" formControlName="maxDaysAhead" />
                  <span class="text-xs font-normal text-muted">Janela máxima no futuro</span>
                </label>
              </div>

              <label class="flex flex-col gap-1 text-sm font-medium">
                Mensagem de apresentação (opcional)
                <textarea
                  gfField
                  rows="3"
                  maxlength="300"
                  formControlName="intro"
                  placeholder="Mensagem de apresentação aos pacientes..."
                ></textarea>
              </label>

              <label class="flex flex-col gap-1 text-sm font-medium">
                Aviso de privacidade
                <textarea
                  gfField
                  rows="6"
                  maxlength="6000"
                  formControlName="privacyNotice"
                  aria-describedby="online-booking-privacy-help"
                ></textarea>
                <span id="online-booking-privacy-help" class="text-sm font-normal text-muted">
                  Este texto é público quando a página está ativa. Identifique a entidade
                  responsável e o contacto de privacidade. Inclua finalidades, bases legais,
                  destinatários e transferências, prazos de conservação, direitos e como reclamar à
                  CNPD. Use texto simples e evite dados de pacientes.
                </span>
              </label>
              @if (!savedPrivacyNotice()) {
                <gf-alert tone="warning">
                  O gabinete ainda não publicou um aviso de privacidade. Guarde o aviso do gabinete
                  antes de divulgar a página aos clientes.
                </gf-alert>
              }

              <gf-alert tone="info">
                Só aparecem profissionais com horário configurado em Horários. Os pacientes não
                recebem SMS nem email: a receção confirma cada pedido por telefone e aceita-o na
                Agenda.
              </gf-alert>
              @if (error()) {
                <gf-alert tone="danger">{{ error() }}</gf-alert>
              }
              @if (notice()) {
                <gf-alert tone="success">{{ notice() }}</gf-alert>
              }

              <div class="flex justify-end pt-2">
                <button
                  gfButton
                  variant="primary"
                  type="submit"
                  [disabled]="
                    form.invalid ||
                    saving() ||
                    (form.controls.enabled.value && !readiness()?.bookablePractitioners?.length)
                  "
                >
                  {{ saving() ? 'A guardar…' : 'Guardar alterações' }}
                </button>
              </div>
            </div>
          </div>

          <!-- Coluna Lateral (Direita - 5 colunas) - Serviços Disponíveis Online -->
          <div class="flex min-w-0 flex-col gap-4 md:col-span-5">
            <div gfCard class="flex flex-col gap-4 p-5 md:p-6">
              <div class="flex items-center justify-between border-b border-line pb-3">
                <div>
                  <h3 class="m-0 text-sm font-bold tracking-wider text-ink uppercase">
                    Serviços Online
                  </h3>
                  <p class="m-0 mt-0.5 text-xs text-muted">Disponíveis na página pública</p>
                </div>
                <gf-badge tone="neutral">{{ selected().size }} de {{ services().length }}</gf-badge>
              </div>

              <fieldset class="m-0 flex min-w-0 flex-col gap-2.5 border-0 p-0">
                @for (service of services(); track service.id) {
                  <label
                    class="flex cursor-pointer flex-row items-center justify-between gap-3 rounded-md border bg-surface px-4 py-3 hover:bg-subtle"
                    [class.border-brand-500]="selected().has(service.id)"
                    [class.bg-brand-50]="selected().has(service.id)"
                    [class.border-line]="!selected().has(service.id)"
                  >
                    <div class="flex min-w-0 items-center gap-3">
                      <input
                        type="checkbox"
                        class="size-5 shrink-0 accent-brand-700"
                        [checked]="selected().has(service.id)"
                        (change)="toggle(service.id)"
                      />
                      <span class="truncate text-sm font-medium text-ink">{{ service.name }}</span>
                    </div>
                    <span
                      class="shrink-0 rounded border border-line bg-subtle px-2 py-0.5 font-mono text-xs font-medium text-muted"
                    >
                      {{ service.durationMinutes }} min
                    </span>
                  </label>
                } @empty {
                  <gf-empty-state
                    title="Ainda não há serviços ativos"
                    description="Crie serviços em Configuração antes de abrir a marcação online."
                  />
                }
              </fieldset>
            </div>
          </div>
        </form>
      }
    </div>
  `,
})
export class OnlineBookingSettingsPage implements OnInit {
  private readonly api = inject(OnlineBookingApi);
  private readonly clinic = inject(ClinicApi);
  protected readonly origin = location.origin;
  protected readonly form = inject(FormBuilder).nonNullable.group({
    enabled: [false],
    slug: ['', [Validators.required, Validators.pattern(/^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$/)]],
    minNoticeHours: [12, [Validators.required, Validators.min(0), Validators.max(168)]],
    maxDaysAhead: [30, [Validators.required, Validators.min(1), Validators.max(180)]],
    intro: [''],
    privacyNotice: ['', [Validators.maxLength(6000)]],
  });
  protected readonly services = signal<Service[]>([]);
  protected readonly selected = signal(new Set<string>());
  protected readonly loading = signal(true);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly copied = signal(false);
  protected readonly readiness = signal<OnlineBookingReadiness | null>(null);
  protected readonly editing = signal<Practitioner | null>(null);
  protected readonly photoPerson = signal<{ id: string; name: string } | null>(null);
  protected readonly savedPrivacyNotice = signal(false);
  private readonly saved = signal<{ slug: string; enabled: boolean } | null>(null);
  private version = 0;
  protected readonly publicUrl = computed(() => {
    const value = this.saved();
    return value?.enabled ? `${this.origin}/marcar/${value.slug}` : null;
  });

  async ngOnInit(): Promise<void> {
    await this.refreshReadiness();
    try {
      const [services, settings] = await Promise.all([
        firstValueFrom(this.clinic.services()),
        firstValueFrom(this.api.settings()),
      ]);
      this.services.set(services.filter((s) => s.active));
      if (settings) {
        this.version = settings.version;
        this.form.setValue({
          enabled: settings.enabled,
          slug: settings.slug,
          minNoticeHours: settings.minNoticeHours,
          maxDaysAhead: settings.maxDaysAhead,
          intro: settings.intro ?? '',
          privacyNotice: settings.privacyNotice ?? '',
        });
        this.selected.set(new Set(settings.serviceIds));
        this.saved.set({ slug: settings.slug, enabled: settings.enabled });
        this.savedPrivacyNotice.set(!!settings.privacyNotice);
      }
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected toggle(id: string): void {
    const next = new Set(this.selected());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.selected.set(next);
  }

  protected editHours(person: { id: string; name: string }): void {
    this.editing.set({ ...person, active: true });
  }

  protected async refreshReadiness(): Promise<void> {
    try {
      this.readiness.set(await firstValueFrom(this.api.readiness()));
    } catch (error) {
      this.readiness.set(null);
      this.error.set(errorMessage(error));
    }
  }

  protected async copy(url: string): Promise<void> {
    await navigator.clipboard?.writeText(url);
    this.copied.set(true);
  }

  protected async save(): Promise<void> {
    if (
      this.form.invalid ||
      this.saving() ||
      (this.form.controls.enabled.value && !this.readiness()?.bookablePractitioners.length)
    )
      return;
    this.saving.set(true);
    this.error.set(null);
    this.notice.set(null);
    const value = this.form.getRawValue();
    try {
      const result = await firstValueFrom(
        this.api.saveSettings({
          ...value,
          intro: value.intro.trim() || null,
          privacyNotice: value.privacyNotice.trim(),
          serviceIds: [...this.selected()],
          version: this.version,
        }),
      );
      this.version = result.version;
      this.saved.set({ slug: result.slug, enabled: result.enabled });
      this.savedPrivacyNotice.set(!!result.privacyNotice);
      this.notice.set(
        result.enabled
          ? 'Guardado. A página de marcação está ativa.'
          : 'Guardado. A página está desativada.',
      );
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
