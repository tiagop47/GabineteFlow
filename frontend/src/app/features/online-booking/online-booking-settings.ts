import { ChangeDetectionStrategy, Component, computed, inject, OnInit, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { Service } from '../../core/models';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { OnlineBookingApi } from './online-booking-api';

/** Clinic configuration of the public booking page (/marcacao-online, Admin). */
@Component({
  selector: 'gf-online-booking-settings',
  imports: [ReactiveFormsModule, PageHeader, ...UI_PRIMITIVES],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="space-y-6 max-w-6xl mx-auto">
      <gf-page-header
        title="Marcação online"
        description="Página pública onde os pacientes pedem marcação. Cada pedido reserva o horário até a receção o aceitar."
      />
      @if (loading()) {
        <p class="text-sm text-muted" role="status">A carregar…</p>
      } @else {
        <form [formGroup]="form" (ngSubmit)="save()" class="grid grid-cols-1 md:grid-cols-12 gap-6 items-start">
          <!-- Coluna Principal (Esquerda - 7 colunas) -->
          <div class="md:col-span-7 flex flex-col gap-5">
            <div gfCard class="p-5 md:p-6 flex flex-col gap-5">
              <label class="flex flex-row cursor-pointer items-center gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle">
                <input type="checkbox" formControlName="enabled" class="size-5 shrink-0 accent-brand-700" />
                <div class="flex flex-col">
                  <span class="text-sm font-semibold text-ink">Página de marcação ativa</span>
                  <span class="text-xs text-muted font-normal">Permitir que os pacientes peçam marcações através do link público</span>
                </div>
              </label>

              <label class="flex flex-col gap-1 text-sm font-medium">
                Endereço da página
                <span class="flex items-center gap-2">
                  <span class="text-muted text-xs font-mono">{{ origin }}/marcar/</span>
                  <input gfField formControlName="slug" autocomplete="off" aria-describedby="slug-help" placeholder="nome-da-clinica" />
                </span>
                <span id="slug-help" class="text-xs font-normal text-muted">Letras minúsculas, números e hífenes. Use este link no site, no perfil Google e no Instagram.</span>
              </label>
              @if (publicUrl(); as url) {
                <div class="flex flex-wrap items-center justify-between gap-2 p-3 bg-subtle rounded-md border border-line text-xs font-mono">
                  <a [href]="url" target="_blank" rel="noopener" class="font-semibold text-ink underline truncate max-w-md">{{ url }}</a>
                  <button gfButton variant="secondary" type="button" (click)="copy(url)">{{ copied() ? 'Copiado!' : 'Copiar link' }}</button>
                </div>
              }

              <div class="grid gap-4 sm:grid-cols-2">
                <label class="flex flex-col gap-1 text-sm font-medium">
                  Antecedência mínima (horas)
                  <input gfField type="number" min="0" max="168" formControlName="minNoticeHours" />
                  <span class="text-xs text-muted font-normal">Tempo mínimo antes da consulta</span>
                </label>
                <label class="flex flex-col gap-1 text-sm font-medium">
                  Marcação até (dias)
                  <input gfField type="number" min="1" max="180" formControlName="maxDaysAhead" />
                  <span class="text-xs text-muted font-normal">Janela máxima no futuro</span>
                </label>
              </div>

              <label class="flex flex-col gap-1 text-sm font-medium">
                Mensagem de apresentação (opcional)
                <textarea gfField rows="3" maxlength="300" formControlName="intro" placeholder="Mensagem de apresentação aos pacientes..."></textarea>
              </label>

              <gf-alert tone="info">
                Só aparecem profissionais com horário configurado em Horários. Os pacientes não recebem SMS nem email:
                a receção confirma cada pedido por telefone e aceita-o na Agenda.
              </gf-alert>
              @if (error()) {
                <gf-alert tone="danger">{{ error() }}</gf-alert>
              }
              @if (notice()) {
                <gf-alert tone="success">{{ notice() }}</gf-alert>
              }

              <div class="flex justify-end pt-2">
                <button gfButton variant="primary" type="submit" [disabled]="form.invalid || saving()">
                  {{ saving() ? 'A guardar…' : 'Guardar alterações' }}
                </button>
              </div>
            </div>
          </div>

          <!-- Coluna Lateral (Direita - 5 colunas) - Serviços Disponíveis Online -->
          <div class="md:col-span-5 flex flex-col gap-4">
            <div gfCard class="p-5 md:p-6 flex flex-col gap-4">
              <div class="flex items-center justify-between pb-3 border-b border-line">
                <div>
                  <h3 class="text-sm font-bold text-ink uppercase tracking-wider m-0">Serviços Online</h3>
                  <p class="text-xs text-muted m-0 mt-0.5">Disponíveis na página pública</p>
                </div>
                <gf-badge tone="neutral">{{ selected().size }} de {{ services().length }}</gf-badge>
              </div>

              <fieldset class="m-0 flex flex-col gap-2.5 border-0 p-0">
                @for (service of services(); track service.id) {
                  <label class="flex flex-row cursor-pointer items-center justify-between gap-3 rounded-md border bg-surface px-4 py-3 hover:bg-subtle"
                    [class.border-brand-500]="selected().has(service.id)" [class.bg-brand-50]="selected().has(service.id)"
                    [class.border-line]="!selected().has(service.id)">
                    <div class="flex items-center gap-3 min-w-0">
                      <input type="checkbox" class="size-5 shrink-0 accent-brand-700" [checked]="selected().has(service.id)" (change)="toggle(service.id)" />
                      <span class="text-sm font-medium text-ink truncate">{{ service.name }}</span>
                    </div>
                    <span class="text-xs font-mono font-medium text-muted shrink-0 bg-subtle px-2 py-0.5 rounded border border-line">
                      {{ service.durationMinutes }} min
                    </span>
                  </label>
                } @empty {
                  <gf-empty-state title="Ainda não há serviços ativos" description="Crie serviços em Configuração antes de abrir a marcação online." />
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
  });
  protected readonly services = signal<Service[]>([]);
  protected readonly selected = signal(new Set<string>());
  protected readonly loading = signal(true);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly copied = signal(false);
  private readonly saved = signal<{ slug: string; enabled: boolean } | null>(null);
  private version = 0;
  protected readonly publicUrl = computed(() => {
    const value = this.saved();
    return value?.enabled ? `${this.origin}/marcar/${value.slug}` : null;
  });

  async ngOnInit(): Promise<void> {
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
        });
        this.selected.set(new Set(settings.serviceIds));
        this.saved.set({ slug: settings.slug, enabled: settings.enabled });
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

  protected async copy(url: string): Promise<void> {
    await navigator.clipboard?.writeText(url);
    this.copied.set(true);
  }

  protected async save(): Promise<void> {
    this.saving.set(true);
    this.error.set(null);
    this.notice.set(null);
    const value = this.form.getRawValue();
    try {
      const result = await firstValueFrom(
        this.api.saveSettings({
          ...value,
          intro: value.intro.trim() || null,
          serviceIds: [...this.selected()],
          version: this.version,
        }),
      );
      this.version = result.version;
      this.saved.set({ slug: result.slug, enabled: result.enabled });
      this.notice.set(result.enabled ? 'Guardado. A página de marcação está ativa.' : 'Guardado. A página está desativada.');
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
