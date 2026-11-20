import { HttpErrorResponse } from '@angular/common/http';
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
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { Practitioner, Service } from '../../core/models';
import { AvailabilityEditor } from '../availability/availability-editor';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import {
  OnlineBookingApi,
  OnlineBookingReadiness,
  PublicProfile,
  SavePublicProfile,
} from './online-booking-api';
import { OnlineBookingNewsEditor } from './online-booking-news-editor';
import { OnlineBookingPhotoEditor } from './online-booking-photo-editor';

type PagePublishedMode = 'auto' | 'published' | 'hidden';

/** Clinic configuration of the public booking page (/marcacao-online, Admin). */
@Component({
  selector: 'gf-online-booking-settings',
  imports: [
    ReactiveFormsModule,
    PageHeader,
    AvailabilityEditor,
    OnlineBookingNewsEditor,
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
                  <div class="flex flex-wrap items-center gap-2">
                    @if (publicHomeUrl(); as homeUrl) {
                      <a
                        gfButton
                        variant="secondary"
                        [href]="homeUrl"
                        target="_blank"
                        rel="noopener"
                      >
                        Ver página pública
                      </a>
                    }
                    <button gfButton variant="secondary" type="button" (click)="copy(url)">
                      {{ copied() ? 'Copiado!' : 'Copiar link' }}
                    </button>
                  </div>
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
                Mensagem da marcação online (opcional)
                <textarea
                  gfField
                  rows="3"
                  maxlength="300"
                  formControlName="intro"
                  aria-describedby="booking-intro-help"
                  placeholder="Ex.: Escolha o serviço e envie o seu pedido de marcação."
                ></textarea>
                <span id="booking-intro-help" class="text-sm font-normal text-muted">
                  Aparece no início da marcação e na página pública do gabinete, abaixo da frase da
                  página pública.
                </span>
              </label>
              <figure
                aria-labelledby="booking-intro-preview"
                class="m-0 grid gap-2 rounded-md border border-line bg-subtle p-4"
              >
                <figcaption id="booking-intro-preview" class="text-xs font-medium text-muted">
                  Pré-visualização · Formulário de marcação
                </figcaption>
                <p class="m-0 font-semibold text-ink">Marcação online</p>
                <p class="m-0 text-sm leading-relaxed wrap-anywhere text-muted">
                  {{
                    form.controls.intro.value.trim() ||
                      'Escolha o serviço e a hora que lhe dão mais jeito.'
                  }}
                </p>
              </figure>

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
                <gf-alert tone="danger">
                  {{ error() }}
                  @if (settingsStale()) {
                    <p class="m-0 mt-1 text-xs">
                      Atualizar carrega a versão mais recente e substitui as alterações por guardar.
                    </p>
                    <button
                      gfButton
                      variant="secondary"
                      type="button"
                      class="mt-2 block"
                      [disabled]="saving()"
                      (click)="loadSettingsAndServices()"
                    >
                      Atualizar dados
                    </button>
                  }
                </gf-alert>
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

        <section
          gfCard
          class="flex flex-col gap-5 p-5 md:p-6"
          aria-labelledby="public-profile-title"
        >
          <div class="flex flex-wrap items-start justify-between gap-3 border-b border-line pb-4">
            <div>
              <h2 id="public-profile-title" class="m-0 text-lg font-semibold">
                Página pública do gabinete
              </h2>
              <p class="m-0 mt-1 text-sm text-muted">
                Informação apresentada aos visitantes em
                <span class="font-mono text-xs">{{ publicHomePath() }}</span
                >. Só são visíveis as secções ativas com conteúdo preenchido.
              </p>
            </div>
            @if (publicHomeUrl(); as homeUrl) {
              <a gfButton variant="secondary" [href]="homeUrl" target="_blank" rel="noopener">
                Ver página pública
              </a>
            }
          </div>

          @if (profileLoading()) {
            <p class="m-0 text-sm text-muted" role="status">A carregar perfil público…</p>
          } @else if (!profileLoaded() && profileError()) {
            <gf-alert tone="danger">
              {{ profileError() }}
              <button
                gfButton
                variant="secondary"
                type="button"
                class="mt-2 block"
                (click)="loadProfile()"
              >
                Tentar novamente
              </button>
            </gf-alert>
          } @else {
            <form [formGroup]="profileForm" (ngSubmit)="saveProfile()" class="flex flex-col gap-5">
              <div class="grid gap-4 md:grid-cols-2">
                <label class="flex flex-col gap-1 text-sm font-medium md:col-span-2">
                  Frase da página pública (opcional)
                  <input
                    gfField
                    maxlength="120"
                    formControlName="tagline"
                    aria-describedby="booking-tagline-help"
                    placeholder="Ex.: Fisioterapia e reabilitação no centro do Porto"
                  />
                  <span id="booking-tagline-help" class="text-sm font-normal text-muted">
                    Aparece logo abaixo do nome do gabinete, apenas na página pública. Até 120
                    caracteres. A pré-visualização inclui a mensagem de marcação já guardada.
                  </span>
                </label>
                <figure
                  aria-labelledby="booking-tagline-preview"
                  class="m-0 grid gap-2 rounded-md border border-line bg-subtle p-4 md:col-span-2"
                >
                  <figcaption id="booking-tagline-preview" class="text-xs font-medium text-muted">
                    Pré-visualização · Página pública do gabinete
                  </figcaption>
                  <p class="m-0 font-semibold wrap-anywhere text-ink">{{ clinicName() }}</p>
                  @if (profileForm.controls.tagline.value.trim(); as tagline) {
                    <p class="m-0 text-base font-medium wrap-anywhere text-ink">{{ tagline }}</p>
                  }
                  @if (savedIntro(); as intro) {
                    @if (intro !== profileForm.controls.tagline.value.trim()) {
                      <p class="m-0 text-sm leading-relaxed wrap-anywhere text-muted">
                        {{ intro }}
                      </p>
                    }
                  }
                </figure>

                <label class="flex flex-col gap-1 text-sm font-medium md:col-span-2">
                  Sobre nós (opcional)
                  <textarea
                    gfField
                    rows="4"
                    maxlength="2000"
                    formControlName="about"
                    placeholder="Descreva a abordagem, especialidades e o ambiente do espaço…"
                  ></textarea>
                  <span class="text-xs font-normal text-muted">
                    Texto simples com quebras de linha, até 2000 caracteres.
                  </span>
                </label>

                <label class="flex flex-col gap-1 text-sm font-medium md:col-span-2">
                  Morada (opcional)
                  <input
                    gfField
                    maxlength="200"
                    formControlName="addressLine"
                    placeholder="Ex.: Rua das Flores, 120, 1.º Esq."
                  />
                </label>

                <label class="flex flex-col gap-1 text-sm font-medium">
                  Código postal (opcional)
                  <input
                    gfField
                    maxlength="20"
                    formControlName="postalCode"
                    placeholder="Ex.: 4050-262"
                  />
                </label>

                <label class="flex flex-col gap-1 text-sm font-medium">
                  Localidade (opcional)
                  <input gfField maxlength="100" formControlName="city" placeholder="Ex.: Porto" />
                </label>

                <label class="flex flex-col gap-1 text-sm font-medium">
                  Telefone público (opcional)
                  <input
                    gfField
                    type="tel"
                    maxlength="30"
                    formControlName="phone"
                    placeholder="Ex.: +351 220 000 000"
                  />
                  @if (profileForm.controls.phone.touched && profileForm.controls.phone.invalid) {
                    <span class="text-xs text-danger">
                      Indique pelo menos um algarismo. Use apenas algarismos, espaços e os símbolos
                      +, -, ( ).
                    </span>
                  }
                </label>

                <label class="flex flex-col gap-1 text-sm font-medium">
                  Email público (opcional)
                  <input
                    gfField
                    type="email"
                    maxlength="200"
                    formControlName="email"
                    placeholder="Ex.: contacto@exemplo.pt"
                  />
                  @if (profileForm.controls.email.touched && profileForm.controls.email.invalid) {
                    <span class="text-xs text-danger">Indique um email válido ou deixe vazio.</span>
                  }
                </label>

                <label class="flex flex-col gap-1 text-sm font-medium md:col-span-2">
                  Horário de funcionamento (opcional)
                  <textarea
                    gfField
                    rows="3"
                    maxlength="500"
                    formControlName="openingHours"
                    placeholder="Ex.: Segunda a sexta: 09:00–19:00&#10;Sábado: 09:00–13:00"
                  ></textarea>
                  <span class="text-xs font-normal text-muted">Até 500 caracteres.</span>
                </label>
              </div>

              <!-- Destaques -->
              <div class="flex flex-col gap-3 rounded-md border border-line bg-subtle p-4">
                <div class="flex items-center justify-between gap-2">
                  <span class="text-sm font-semibold text-ink">Destaques do gabinete</span>
                  <gf-badge tone="neutral">{{ highlights().length }} / 6</gf-badge>
                </div>
                <div class="flex flex-col gap-2 sm:flex-row">
                  <input
                    gfField
                    type="text"
                    maxlength="80"
                    aria-label="Novo destaque"
                    placeholder="Ex.: Estacionamento gratuito nas proximidades"
                    [value]="newHighlight()"
                    [disabled]="highlights().length >= 6 || profileSaving()"
                    (input)="onHighlightInput($any($event.target).value)"
                    (keydown.enter)="$event.preventDefault(); addHighlight()"
                    class="min-w-0 flex-1"
                  />
                  <button
                    gfButton
                    variant="secondary"
                    type="button"
                    [disabled]="
                      highlights().length >= 6 || !newHighlight().trim() || profileSaving()
                    "
                    (click)="addHighlight()"
                  >
                    Adicionar destaque
                  </button>
                </div>
                @if (highlightError(); as hlErr) {
                  <p class="m-0 text-xs text-danger" role="alert">{{ hlErr }}</p>
                }
                @if (highlights().length) {
                  <ul class="m-0 flex list-none flex-col gap-2 p-0">
                    @for (item of highlights(); track $index) {
                      <li
                        class="flex items-center justify-between gap-3 rounded-md border border-line bg-surface px-3 py-2 text-sm"
                      >
                        <span class="min-w-0 wrap-anywhere text-ink">{{ item }}</span>
                        <button
                          gfButton
                          variant="quiet"
                          type="button"
                          [attr.aria-label]="'Remover destaque ' + item"
                          [disabled]="profileSaving()"
                          (click)="removeHighlight($index)"
                        >
                          Remover
                        </button>
                      </li>
                    }
                  </ul>
                } @else {
                  <p class="m-0 text-xs text-muted">
                    Adicione até 6 pontos curtos (máximo 80 caracteres cada).
                  </p>
                }
              </div>

              <!-- Secções visíveis -->
              <fieldset class="m-0 flex flex-col gap-3 border-0 p-0">
                <legend class="mb-1 text-sm font-semibold text-ink">
                  Secções visíveis na página pública
                </legend>
                <div class="grid gap-3 sm:grid-cols-2">
                  <label
                    class="flex min-h-11 cursor-pointer flex-row items-center gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                  >
                    <input
                      type="checkbox"
                      formControlName="showServices"
                      class="size-5 shrink-0 accent-brand-700"
                    />
                    <span class="text-sm font-medium text-ink">Mostrar serviços</span>
                  </label>
                  <label
                    class="flex min-h-11 cursor-pointer flex-row items-center gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                  >
                    <input
                      type="checkbox"
                      formControlName="showTeam"
                      class="size-5 shrink-0 accent-brand-700"
                    />
                    <span class="text-sm font-medium text-ink">Mostrar equipa</span>
                  </label>
                  <label
                    class="flex min-h-11 cursor-pointer flex-row items-center gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                  >
                    <input
                      type="checkbox"
                      formControlName="showEquipment"
                      class="size-5 shrink-0 accent-brand-700"
                    />
                    <span class="text-sm font-medium text-ink">Mostrar equipamentos</span>
                  </label>
                  <label
                    class="flex min-h-11 cursor-pointer flex-row items-center gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                  >
                    <input
                      type="checkbox"
                      formControlName="showContacts"
                      class="size-5 shrink-0 accent-brand-700"
                    />
                    <span class="text-sm font-medium text-ink">Mostrar contactos e horários</span>
                  </label>
                </div>
                <p class="m-0 text-xs text-muted">
                  A secção de equipamentos mostra apenas máquinas ativas marcadas como públicas em
                  Configuração. Os preços nunca são publicados.
                </p>
              </fieldset>

              <!-- Publicação da página pública -->
              <fieldset class="m-0 flex flex-col gap-3 border-0 p-0">
                <legend class="mb-1 text-sm font-semibold text-ink">
                  Publicação da página pública
                </legend>
                <div class="grid gap-3">
                  @if (savedPagePublished() === null) {
                    <label
                      class="flex min-h-11 cursor-pointer flex-row items-start gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                    >
                      <input
                        type="radio"
                        formControlName="pagePublishedMode"
                        value="auto"
                        class="mt-0.5 size-5 shrink-0 accent-brand-700"
                      />
                      <span class="flex flex-col">
                        <span class="text-sm font-medium text-ink">Automática (predefinição)</span>
                        <span class="text-xs font-normal text-muted">
                          A página pública fica visível apenas enquanto a marcação online estiver
                          ativa.
                        </span>
                      </span>
                    </label>
                  }
                  <label
                    class="flex min-h-11 cursor-pointer flex-row items-start gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                  >
                    <input
                      type="radio"
                      formControlName="pagePublishedMode"
                      value="published"
                      class="mt-0.5 size-5 shrink-0 accent-brand-700"
                    />
                    <span class="flex flex-col">
                      <span class="text-sm font-medium text-ink">Publicada</span>
                      <span class="text-xs font-normal text-muted">
                        Mantém a página pública e as novidades visíveis mesmo quando a marcação
                        online está em pausa.
                      </span>
                    </span>
                  </label>
                  <label
                    class="flex min-h-11 cursor-pointer flex-row items-start gap-3 rounded-md border border-line bg-surface px-4 py-3 hover:bg-subtle"
                  >
                    <input
                      type="radio"
                      formControlName="pagePublishedMode"
                      value="hidden"
                      class="mt-0.5 size-5 shrink-0 accent-brand-700"
                    />
                    <span class="flex flex-col">
                      <span class="text-sm font-medium text-ink">Oculta</span>
                      <span class="text-xs font-normal text-muted">
                        Retira a página pública, mesmo que a marcação online esteja configurada.
                      </span>
                    </span>
                  </label>
                </div>
              </fieldset>

              @if (profileError()) {
                <gf-alert tone="danger">
                  {{ profileError() }}
                  @if (profileStale()) {
                    <button
                      gfButton
                      variant="secondary"
                      type="button"
                      class="mt-2 block"
                      (click)="loadProfile()"
                    >
                      Atualizar dados da página pública
                    </button>
                  }
                </gf-alert>
              }
              @if (profileNotice()) {
                <gf-alert tone="success">{{ profileNotice() }}</gf-alert>
              }

              <div class="flex justify-end pt-1">
                <button
                  gfButton
                  variant="secondary"
                  type="submit"
                  [disabled]="profileForm.invalid || profileSaving()"
                >
                  {{ profileSaving() ? 'A guardar…' : 'Guardar página pública' }}
                </button>
              </div>
            </form>
          }
        </section>

        <gf-online-booking-news-editor />
      }
    </div>
  `,
})
export class OnlineBookingSettingsPage implements OnInit {
  private readonly api = inject(OnlineBookingApi);
  private readonly clinic = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly session = inject(Session);
  protected readonly clinicName = computed(
    () => this.session.user()?.clinicName || 'Nome do gabinete',
  );
  protected readonly origin = location.origin;
  protected readonly form = this.fb.nonNullable.group({
    enabled: [false],
    slug: ['', [Validators.required, Validators.pattern(/^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$/)]],
    minNoticeHours: [12, [Validators.required, Validators.min(0), Validators.max(168)]],
    maxDaysAhead: [30, [Validators.required, Validators.min(1), Validators.max(180)]],
    intro: [''],
    privacyNotice: ['', [Validators.maxLength(6000)]],
  });
  protected readonly savedIntro = signal('');
  protected readonly profileForm = this.fb.nonNullable.group({
    tagline: ['', [Validators.maxLength(120)]],
    about: ['', [Validators.maxLength(2000)]],
    addressLine: ['', [Validators.maxLength(200)]],
    postalCode: ['', [Validators.maxLength(20)]],
    city: ['', [Validators.maxLength(100)]],
    phone: [
      '',
      [Validators.maxLength(30), Validators.pattern(/^(?:\s*|\s*(?=.*\d)[0-9+\s()-]+)$/)],
    ],
    email: ['', [Validators.email, Validators.maxLength(200)]],
    openingHours: ['', [Validators.maxLength(500)]],
    showServices: [true],
    showTeam: [true],
    showEquipment: [false],
    showContacts: [true],
    pagePublishedMode: ['auto' as PagePublishedMode],
  });
  protected readonly savedPagePublished = signal<boolean | null>(null);
  protected readonly highlights = signal<string[]>([]);
  protected readonly newHighlight = signal('');
  protected readonly highlightError = signal<string | null>(null);
  protected readonly profileLoading = signal(true);
  protected readonly profileLoaded = signal(false);
  protected readonly profileSaving = signal(false);
  protected readonly profileError = signal<string | null>(null);
  protected readonly profileNotice = signal<string | null>(null);
  protected readonly profileStale = signal(false);
  private profileVersion = 0;

  protected readonly services = signal<Service[]>([]);
  protected readonly selected = signal(new Set<string>());
  protected readonly loading = signal(true);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly settingsStale = signal(false);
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
  protected readonly publicHomeUrl = computed(() => {
    const value = this.saved();
    if (!value?.slug) return null;
    const override = this.savedPagePublished();
    const visible = override === null ? value.enabled : override;
    return visible ? `/g/${encodeURIComponent(value.slug)}` : null;
  });
  protected readonly publicHomePath = computed(() => {
    const slug = this.saved()?.slug || this.form.controls.slug.value || 'endereco-do-gabinete';
    return `/g/${slug}`;
  });

  async ngOnInit(): Promise<void> {
    await Promise.all([
      this.refreshReadiness(),
      this.loadSettingsAndServices(),
      this.loadProfile(),
    ]);
  }

  protected async loadSettingsAndServices(): Promise<void> {
    this.error.set(null);
    this.settingsStale.set(false);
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
        this.savedIntro.set((settings.intro ?? '').trim());
        this.savedPrivacyNotice.set(!!settings.privacyNotice);
      }
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected async loadProfile(): Promise<void> {
    if (!this.api.profile) {
      this.profileLoading.set(false);
      return;
    }
    this.profileLoading.set(true);
    this.profileError.set(null);
    this.profileStale.set(false);
    try {
      const profile = await firstValueFrom(this.api.profile());
      this.applyProfile(profile);
      this.profileLoaded.set(true);
    } catch (error) {
      this.profileLoaded.set(false);
      this.profileError.set(errorMessage(error));
    } finally {
      this.profileLoading.set(false);
    }
  }

  private applyProfile(profile: PublicProfile): void {
    this.profileVersion = profile.version;
    const published = profile.pagePublished ?? null;
    this.savedPagePublished.set(published);
    const pagePublishedMode: PagePublishedMode =
      published === true ? 'published' : published === false ? 'hidden' : 'auto';
    this.profileForm.reset({
      tagline: profile.tagline ?? '',
      about: profile.about ?? '',
      addressLine: profile.addressLine ?? '',
      postalCode: profile.postalCode ?? '',
      city: profile.city ?? '',
      phone: profile.phone ?? '',
      email: profile.email ?? '',
      openingHours: profile.openingHours ?? '',
      showServices: profile.showServices,
      showTeam: profile.showTeam,
      showEquipment: profile.showEquipment,
      showContacts: profile.showContacts,
      pagePublishedMode,
    });
    this.highlights.set([...(profile.highlights ?? [])]);
    this.newHighlight.set('');
    this.highlightError.set(null);
  }

  protected onHighlightInput(value: string): void {
    this.newHighlight.set(value);
    this.highlightError.set(null);
  }

  protected addHighlight(): void {
    const text = this.newHighlight().trim();
    if (!text) return;
    if (text.length > 80) {
      this.highlightError.set('Cada destaque pode ter no máximo 80 caracteres.');
      return;
    }
    if (this.highlights().length >= 6) {
      this.highlightError.set('Já atingiu o limite de 6 destaques.');
      return;
    }
    this.highlights.update((current) => [...current, text]);
    this.newHighlight.set('');
    this.highlightError.set(null);
  }

  protected removeHighlight(index: number): void {
    this.highlights.update((current) => current.filter((_, i) => i !== index));
    this.highlightError.set(null);
  }

  protected async saveProfile(): Promise<void> {
    this.profileForm.markAllAsTouched();
    if (this.profileForm.invalid || this.profileSaving()) return;
    const draft = this.newHighlight().trim();
    if (draft) {
      if (draft.length > 80) {
        this.highlightError.set('O destaque por adicionar excede 80 caracteres.');
        return;
      }
      if (this.highlights().length >= 6) {
        this.highlightError.set(
          'Já atingiu o limite de 6 destaques. Remova um destaque ou limpe o texto por adicionar antes de guardar.',
        );
        return;
      }
      this.highlights.update((current) => [...current, draft]);
      this.newHighlight.set('');
      this.highlightError.set(null);
    }
    this.profileSaving.set(true);
    this.profileError.set(null);
    this.profileNotice.set(null);
    this.profileStale.set(false);
    const v = this.profileForm.getRawValue();
    const payload: SavePublicProfile = {
      tagline: v.tagline.trim() || null,
      about: v.about.trim() || null,
      addressLine: v.addressLine.trim() || null,
      postalCode: v.postalCode.trim() || null,
      city: v.city.trim() || null,
      phone: v.phone.trim() || null,
      email: v.email.trim() || null,
      openingHours: v.openingHours.trim() || null,
      highlights: this.highlights(),
      showServices: v.showServices,
      showTeam: v.showTeam,
      showEquipment: v.showEquipment,
      showContacts: v.showContacts,
      version: this.profileVersion,
    };
    if (v.pagePublishedMode === 'published') payload.pagePublished = true;
    else if (v.pagePublishedMode === 'hidden') payload.pagePublished = false;
    try {
      const saved = await firstValueFrom(this.api.saveProfile(payload));
      this.applyProfile(saved);
      this.profileNotice.set('Página pública guardada.');
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.profileStale.set(true);
      }
      this.profileError.set(errorMessage(error));
    } finally {
      this.profileSaving.set(false);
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
    this.settingsStale.set(false);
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
      this.savedIntro.set((result.intro ?? '').trim());
      this.savedPrivacyNotice.set(!!result.privacyNotice);
      this.notice.set(
        result.enabled
          ? 'Guardado. A página de marcação está ativa.'
          : 'Guardado. A página está desativada.',
      );
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.settingsStale.set(true);
      }
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
