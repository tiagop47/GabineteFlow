import { HttpErrorResponse } from '@angular/common/http';
import {
  afterNextRender,
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  HostListener,
  inject,
  Injector,
  OnInit,
  signal,
  viewChild,
  viewChildren,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, Validators, ValueChangeEvent } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { firstValueFrom, Observable } from 'rxjs';
import { Session } from '../../core/auth';
import { ClinicApi } from '../../core/clinic-api';
import { injectClinicOperation } from '../../core/clinic-operation';
import { errorMessage } from '../../core/errors';
import { Practitioner, Service } from '../../core/models';
import { DraftDeparture } from '../../core/pos-draft.guard';
import { PageHeader } from '../../shared/ui/page-header';
import { UI_PRIMITIVES } from '../../shared/ui/primitives';
import { Dialog } from '../../shared/dialog';
import {
  OnlineBookingApi,
  OnlineBookingReadiness,
  PublicProfile,
  SavePublicProfile,
} from './online-booking-api';
import { OnlineBookingNewsEditor } from './online-booking-news-editor';
import { OnlineBookingPhotoEditor } from './online-booking-photo-editor';
import { OnlineBookingPublicProfileTab } from './online-booking-public-profile-tab';
import { OnlineBookingQualityCard } from './online-booking-quality-card';
import { OnlineBookingRulesTab } from './online-booking-rules-tab';
import { OnlineBookingServicesTeamTab } from './online-booking-services-team-tab';
import {
  computePageQuality,
  PageQualityInput,
  QualityEquipment,
  QualityItem,
  QualityRetryTarget,
} from './page-quality';
import {
  DEFAULT_ONLINE_BOOKING_TAB,
  HeaderStatusBadge,
  ONLINE_BOOKING_TABS,
  OnlineBookingSettingsForm,
  OnlineBookingTab,
  PagePublishedMode,
  parseOnlineBookingTab,
  PublicProfileForm,
  QuickPublicLink,
} from './online-booking-settings-types';

const NEWER_EDITS_NOTICE = 'Guardado. Há alterações mais recentes por guardar.';

function sameStringSet(a: ReadonlySet<string>, b: ReadonlySet<string>): boolean {
  if (a.size !== b.size) return false;
  for (const item of a) {
    if (!b.has(item)) return false;
  }
  return true;
}

function sameStringArray(a: readonly string[], b: readonly string[]): boolean {
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) {
    if (a[i] !== b[i]) return false;
  }
  return true;
}

/** Clinic configuration of the public booking page (/marcacao-online, Admin). */
@Component({
  selector: 'gf-online-booking-settings',
  imports: [
    PageHeader,
    OnlineBookingNewsEditor,
    OnlineBookingPhotoEditor,
    OnlineBookingRulesTab,
    OnlineBookingServicesTeamTab,
    OnlineBookingPublicProfileTab,
    OnlineBookingQualityCard,
    Dialog,
    ...UI_PRIMITIVES,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './online-booking-settings.html',
})
export class OnlineBookingSettingsPage implements OnInit {
  private readonly api = inject(OnlineBookingApi);
  private readonly clinic = inject(ClinicApi);
  private readonly fb = inject(FormBuilder);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);

  private readonly tabScroller = viewChild<ElementRef<HTMLDivElement>>('tabScroller');
  private readonly tabButtons = viewChildren<ElementRef<HTMLButtonElement>>('tabButton');
  private copyResetTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly equipmentLoadOp = injectClinicOperation();
  private readonly settingsLoadOp = injectClinicOperation();
  private readonly profileLoadOp = injectClinicOperation();
  private readonly readinessLoadOp = injectClinicOperation();
  private readonly profileSaveOp = injectClinicOperation();
  private readonly settingsSaveOp = injectClinicOperation();

  protected readonly tabs = ONLINE_BOOKING_TABS;
  protected readonly activeTab = signal<OnlineBookingTab>(
    parseOnlineBookingTab(this.route.snapshot.queryParamMap.get('tab')),
  );

  protected readonly clinicName = computed(
    () => this.session.user()?.clinicName || 'Nome do gabinete',
  );
  protected readonly origin = location.origin;

  protected readonly form: OnlineBookingSettingsForm = this.fb.nonNullable.group({
    enabled: [false],
    slug: ['', [Validators.required, Validators.pattern(/^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$/)]],
    minNoticeHours: [12, [Validators.required, Validators.min(0), Validators.max(168)]],
    maxDaysAhead: [30, [Validators.required, Validators.min(1), Validators.max(180)]],
    intro: [''],
    privacyNotice: ['', [Validators.maxLength(6000)]],
    preIntakeEnabled: [false],
  });
  protected readonly savedIntro = signal('');

  protected readonly profileForm: PublicProfileForm = this.fb.nonNullable.group({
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
    showPrices: [false],
    pagePublishedMode: ['auto' as PagePublishedMode],
  });
  protected readonly savedPagePublished = signal<boolean | null>(null);
  protected readonly highlights = signal<string[]>([]);
  private readonly savedHighlights = signal<string[]>([]);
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
  private readonly savedServiceIds = signal(new Set<string>());
  protected readonly loading = signal(true);
  protected readonly settingsLoaded = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly settingsStale = signal(false);
  protected readonly notice = signal<string | null>(null);
  protected readonly copied = signal(false);
  protected readonly copyError = signal<string | null>(null);
  protected readonly readiness = signal<OnlineBookingReadiness | null>(null);
  protected readonly editing = signal<Practitioner | null>(null);
  protected readonly photoPerson = signal<{ id: string; name: string } | null>(null);

  // Public page quality checklist assets (lightweight flags from profile, equipment and readiness).
  protected readonly coverPresent = signal<boolean | null>(null);
  protected readonly equipmentStates = signal<QualityEquipment[] | 'loading' | 'error'>('loading');
  protected readonly readinessState = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly qualityConfirm = signal<'settings' | 'profile' | null>(null);
  private readonly saved = signal<{ slug: string; enabled: boolean } | null>(null);
  private version = 0;

  private readonly formTick = signal(0);
  private readonly profileFormTick = signal(0);
  private rulesDraftRev = 0;
  private profileDraftRev = 0;

  protected readonly settingsFormInvalid = computed(() => {
    this.formTick();
    return this.form.invalid;
  });
  protected readonly settingsFormDirty = computed(() => {
    this.formTick();
    return this.form.dirty;
  });
  protected readonly servicesDirty = computed(
    () => !sameStringSet(this.selected(), this.savedServiceIds()),
  );
  protected readonly activationBlocked = computed(() => {
    this.formTick();
    return (
      this.form.controls.enabled.value &&
      this.readinessState() === 'loaded' &&
      !this.readiness()?.bookablePractitioners.length
    );
  });
  protected readonly preIntakeBlocked = computed(() => {
    this.formTick();
    return (
      this.form.controls.preIntakeEnabled.value &&
      this.form.controls.privacyNotice.value.trim().length === 0
    );
  });
  protected readonly settingsSaveDisabled = computed(
    () =>
      !this.settingsLoaded() ||
      this.settingsFormInvalid() ||
      this.saving() ||
      this.activationBlocked(),
  );

  protected readonly profileFormInvalid = computed(() => {
    this.profileFormTick();
    return this.profileForm.invalid;
  });
  protected readonly profileDirty = computed(() => {
    this.profileFormTick();
    return (
      this.profileForm.dirty ||
      !sameStringArray(this.highlights(), this.savedHighlights()) ||
      this.newHighlight().trim().length > 0
    );
  });
  protected readonly profileSaveDisabled = computed(
    () => this.profileFormInvalid() || this.profileSaving(),
  );

  protected readonly publicUrl = computed(() => {
    if (!this.settingsLoaded()) return null;
    const value = this.saved();
    return value?.enabled ? `${this.origin}/marcar/${encodeURIComponent(value.slug)}` : null;
  });
  protected readonly publicHomeUrl = computed(() => {
    if (!this.settingsLoaded() || !this.profileLoaded()) return null;
    const value = this.saved();
    if (!value?.slug) return null;
    const override = this.savedPagePublished();
    const visible = override === null ? value.enabled : override;
    return visible ? `/g/${encodeURIComponent(value.slug)}` : null;
  });
  protected readonly publicHomePath = computed(() => {
    this.formTick();
    const slug = this.saved()?.slug || this.form.controls.slug.value || 'endereco-do-gabinete';
    return `/g/${slug}`;
  });
  protected readonly hasPublicAddress = computed(() => !!this.saved()?.slug);
  protected readonly savedSlug = computed(() => this.saved()?.slug ?? null);

  protected readonly bookingStatus = computed<HeaderStatusBadge>(() => {
    if (!this.settingsLoaded()) {
      return { label: 'Marcação: Indisponível', tone: 'warning' };
    }
    const persisted = this.saved();
    if (!persisted) {
      return { label: 'Marcação: Por configurar', tone: 'neutral' };
    }
    return persisted.enabled
      ? { label: 'Marcação: Ativa', tone: 'success' }
      : { label: 'Marcação: Inativa', tone: 'neutral' };
  });

  protected readonly publicPageStatus = computed<HeaderStatusBadge>(() => {
    if (this.profileLoading()) {
      return { label: 'Página pública: A verificar…', tone: 'neutral' };
    }
    if (!this.settingsLoaded() || !this.profileLoaded()) {
      return { label: 'Página pública: Indisponível', tone: 'warning' };
    }
    const persisted = this.saved();
    if (!persisted?.slug) {
      return { label: 'Página pública: Por configurar', tone: 'neutral' };
    }
    const override = this.savedPagePublished();
    const visible = override === null ? persisted.enabled : override;
    return visible
      ? { label: 'Página pública: Publicada', tone: 'success' }
      : { label: 'Página pública: Oculta', tone: 'neutral' };
  });

  protected readonly qualityPreviewHref = computed(() => this.publicHomeUrl());
  protected readonly isPagePublished = computed(() => this.publicHomeUrl() !== null);

  protected readonly quality = computed(() => {
    this.formTick();
    this.profileFormTick();
    const profile = this.profileForm.controls;
    const settings = this.form.controls;
    const teamState = this.readinessState();
    const team: PageQualityInput['team'] =
      teamState === 'loading'
        ? 'loading'
        : teamState === 'error'
          ? 'error'
          : (this.readiness()?.bookablePractitioners ?? []).map((person) => ({
              id: person.id,
              name: person.name,
              hasPhoto: person.hasPublishedPhoto === true,
            }));
    const input: PageQualityInput = {
      tagline: profile.tagline.value,
      addressLine: profile.addressLine.value,
      postalCode: profile.postalCode.value,
      city: profile.city.value,
      phone: profile.phone.value,
      email: profile.email.value,
      openingHours: profile.openingHours.value,
      privacyNotice: settings.privacyNotice.value,
      showContacts: profile.showContacts.value,
      showTeam: profile.showTeam.value,
      services: this.services(),
      selectedServiceIds: this.selected(),
      highlights: this.highlights(),
      coverPresent: this.coverPresent(),
      equipment: this.equipmentStates(),
      team,
    };
    return computePageQuality(input);
  });

  protected readonly qualityMissingTitles = computed(() =>
    this.quality().missingEssential.map((item) => item.title),
  );

  protected readonly quickLink = computed<QuickPublicLink | null>(() => {
    const bookingUrl = this.publicUrl();
    if (bookingUrl) {
      return {
        label: 'Link de marcação',
        href: bookingUrl,
        displayUrl: bookingUrl,
        copyUrl: bookingUrl,
      };
    }
    const homeUrl = this.publicHomeUrl();
    if (homeUrl) {
      const fullHomeUrl = `${this.origin}${homeUrl}`;
      return {
        label: 'Link da página pública',
        href: homeUrl,
        displayUrl: fullHomeUrl,
        copyUrl: fullHomeUrl,
      };
    }
    return null;
  });

  constructor() {
    this.form.events.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((event) => {
      if (event instanceof ValueChangeEvent) this.rulesDraftRev++;
      this.formTick.update((n) => n + 1);
    });
    this.form.controls.privacyNotice.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.syncPreIntakeAvailability());
    this.syncPreIntakeAvailability();
    this.profileForm.events.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((event) => {
      if (event instanceof ValueChangeEvent) this.profileDraftRev++;
      this.profileFormTick.update((n) => n + 1);
    });
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      const current = this.activeTab();
      const target = parseOnlineBookingTab(params.get('tab'));
      this.activeTab.set(target);
      const focused = document.activeElement;
      if (
        current !== target &&
        (focused?.id === `online-booking-tab-${current}` ||
          focused?.closest(`#online-booking-panel-${current}`))
      ) {
        this.focusTabButton(target);
      }
    });
    afterRenderEffect(() => {
      const tab = this.activeTab();
      const scroller = this.tabScroller()?.nativeElement;
      const buttons = this.tabButtons();
      if (!scroller || !buttons.length) return;
      const index = this.tabs.findIndex((item) => item.id === tab);
      const button = buttons[index]?.nativeElement;
      if (!button) return;
      this.revealTabInScroller(scroller, button);
    });
    this.destroyRef.onDestroy(() => this.clearCopyResetTimer());
  }

  async ngOnInit(): Promise<void> {
    await Promise.all([
      this.refreshReadiness(),
      this.loadSettingsAndServices(),
      this.loadProfile(),
      this.loadEquipment(),
    ]);
  }

  protected async loadEquipment(): Promise<void> {
    const op = this.equipmentLoadOp.begin();
    this.equipmentStates.set('loading');
    try {
      const list = await firstValueFrom(this.clinic.equipment());
      if (!op.current()) return;
      const published = list
        .filter((item) => item.active && item.published)
        .map((item): QualityEquipment => ({
          id: item.id,
          name: item.name,
          hasPhoto: item.hasPublishedPhoto === true,
          hasDescription: !!item.publicDescription?.trim(),
        }));
      this.equipmentStates.set(published);
    } catch {
      if (!op.current()) return;
      this.equipmentStates.set('error');
    } finally {
      if (op.ownsBusy() && this.equipmentStates() === 'loading') {
        this.equipmentStates.set('error');
      }
    }
  }

  protected onCoverPhotoChanged(present: boolean): void {
    this.coverPresent.set(present);
  }

  protected retryQualityItem(target: QualityRetryTarget): void {
    if (target === 'equipment') void this.loadEquipment();
    else void this.refreshReadiness();
  }

  protected hasTabUnsavedChanges(tab: OnlineBookingTab): boolean {
    if (tab === 'marcacao') return this.settingsFormDirty();
    if (tab === 'servicos-equipa') return this.servicesDirty();
    if (tab === 'pagina-publica') return this.profileDirty();
    return false;
  }

  /** canDeactivate contract: any dirty tab counts, drafts survive tab switches but not route leaves. */
  hasUnsavedChanges(): boolean {
    return this.settingsFormDirty() || this.servicesDirty() || this.profileDirty();
  }

  private readonly departure = new DraftDeparture();
  protected readonly leavePromptOpen = this.departure.pending;

  /** Resolves true only when the user chooses to leave the page. */
  requestLeaveConfirmation(): Observable<boolean> {
    return this.departure.request();
  }

  protected resolveLeave(allow: boolean): void {
    this.departure.answer(allow);
  }

  protected async selectTab(tab: OnlineBookingTab, focusButton = false): Promise<void> {
    if (focusButton) this.focusTabButton(tab);
    if (tab === this.activeTab()) return;
    // Drafts persist across tabs (same component), so switching never drops work.
    await this.navigateToTab(tab);
  }

  private async navigateToTab(tab: OnlineBookingTab): Promise<void> {
    await this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { tab },
      queryParamsHandling: 'merge',
    });
  }

  /** Reload or tab close would drop every dirty tab silently; ask the browser first. */
  @HostListener('window:beforeunload', ['$event'])
  protected onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) {
      event.preventDefault();
      event.returnValue = '';
    }
  }

  protected reviewInvalidRules(): void {
    this.form.markAllAsTouched();
    this.selectTab('marcacao', true);
  }

  protected onTabKeydown(event: KeyboardEvent, currentIndex: number): void {
    let nextIndex: number;
    switch (event.key) {
      case 'ArrowRight':
        nextIndex = (currentIndex + 1) % this.tabs.length;
        break;
      case 'ArrowLeft':
        nextIndex = (currentIndex - 1 + this.tabs.length) % this.tabs.length;
        break;
      case 'Home':
        nextIndex = 0;
        break;
      case 'End':
        nextIndex = this.tabs.length - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    const nextTab = this.tabs[nextIndex]?.id ?? DEFAULT_ONLINE_BOOKING_TAB;
    this.selectTab(nextTab, true);
  }

  private focusTabButton(tab: OnlineBookingTab): void {
    const index = this.tabs.findIndex((item) => item.id === tab);
    if (index < 0) return;
    this.tabButtons()[index]?.nativeElement.focus();
  }

  private revealTabInScroller(scroller: HTMLElement, button: HTMLButtonElement): void {
    const scrollerRect = scroller.getBoundingClientRect();
    const buttonRect = button.getBoundingClientRect();
    if (buttonRect.width === 0 || scrollerRect.width === 0) return;

    if (buttonRect.left < scrollerRect.left) {
      scroller.scrollLeft += buttonRect.left - scrollerRect.left;
    } else if (buttonRect.right > scrollerRect.right) {
      scroller.scrollLeft += buttonRect.right - scrollerRect.right;
    }
  }

  private clearCopyResetTimer(): void {
    if (this.copyResetTimer !== null) {
      clearTimeout(this.copyResetTimer);
      this.copyResetTimer = null;
    }
  }

  private resetCopyFeedback(): void {
    this.clearCopyResetTimer();
    this.copied.set(false);
    this.copyError.set(null);
  }

  protected async loadSettingsAndServices(): Promise<void> {
    this.settingsSaveOp.invalidate();
    this.saving.set(false);
    const op = this.settingsLoadOp.begin();
    this.error.set(null);
    this.settingsStale.set(false);
    try {
      const [services, settings] = await Promise.all([
        firstValueFrom(this.clinic.services()),
        firstValueFrom(this.api.settings()),
      ]);
      if (!op.current()) return;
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
          preIntakeEnabled: settings.preIntakeEnabled ?? false,
        });
        this.form.markAsPristine();
        const serviceIds = new Set(settings.serviceIds ?? []);
        this.selected.set(serviceIds);
        this.savedServiceIds.set(new Set(serviceIds));
        this.saved.set({ slug: settings.slug, enabled: settings.enabled });
        this.savedIntro.set((settings.intro ?? '').trim());
        this.syncPreIntakeAvailability();
      } else {
        this.saved.set(null);
        this.savedServiceIds.set(new Set());
        this.savedIntro.set('');
      }
      this.settingsLoaded.set(true);
      this.resetCopyFeedback();
    } catch (error) {
      if (!op.current()) return;
      this.settingsLoaded.set(false);
      this.error.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.loading.set(false);
    }
  }

  protected async loadProfile(): Promise<void> {
    if (!this.api.profile) {
      this.profileLoading.set(false);
      return;
    }
    this.profileSaveOp.invalidate();
    this.profileSaving.set(false);
    const op = this.profileLoadOp.begin();
    this.profileLoading.set(true);
    this.profileError.set(null);
    this.profileStale.set(false);
    try {
      const profile = await firstValueFrom(this.api.profile());
      if (!op.current()) return;
      this.updateSavedProfile(profile);
      this.resetProfileDraft(profile);
    } catch (error) {
      if (!op.current()) return;
      this.profileLoaded.set(false);
      this.profileError.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.profileLoading.set(false);
    }
  }

  private updateSavedProfile(profile: PublicProfile): void {
    this.profileVersion = profile.version;
    this.savedPagePublished.set(profile.pagePublished ?? null);
    this.savedHighlights.set([...(profile.highlights ?? [])]);
    this.coverPresent.set(profile.hasCoverPhoto === true);
    this.profileLoaded.set(true);
    this.resetCopyFeedback();
  }

  private resetProfileDraft(profile: PublicProfile): void {
    const published = profile.pagePublished;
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
      showPrices: profile.showPrices === true,
      pagePublishedMode,
    });
    this.highlights.set([...this.savedHighlights()]);
    this.newHighlight.set('');
    this.highlightError.set(null);
  }

  protected onHighlightInput(value: string): void {
    this.profileDraftRev++;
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
    this.profileDraftRev++;
    this.highlights.update((current) => [...current, text]);
    this.newHighlight.set('');
    this.highlightError.set(null);
  }

  protected removeHighlight(index: number): void {
    this.profileDraftRev++;
    this.highlights.update((current) => current.filter((_, i) => i !== index));
    this.highlightError.set(null);
  }

  protected saveProfile(): void {
    this.profileForm.markAllAsTouched();
    if (this.profileForm.invalid || this.profileSaving()) return;
    if (this.needsPublishConfirm('profile')) {
      this.qualityConfirm.set('profile');
      return;
    }
    void this.performProfileSave();
  }

  private async performProfileSave(): Promise<void> {
    if (!this.absorbDraftHighlight()) return;
    const op = this.profileSaveOp.begin();
    this.profileSaving.set(true);
    this.profileError.set(null);
    this.profileNotice.set(null);
    this.profileStale.set(false);
    const draftRev = this.profileDraftRev;
    const payload = this.buildPublicProfilePayload();
    try {
      const saved = await firstValueFrom(this.api.saveProfile(payload));
      if (!op.current()) return;
      this.updateSavedProfile(saved);
      if (this.profileDraftRev !== draftRev) {
        this.profileForm.markAsDirty();
        this.profileNotice.set(NEWER_EDITS_NOTICE);
        return;
      }
      this.resetProfileDraft(saved);
      this.profileNotice.set('Página pública guardada.');
    } catch (error) {
      if (!op.current()) return;
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.profileStale.set(true);
      }
      this.profileError.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.profileSaving.set(false);
    }
  }

  private absorbDraftHighlight(): boolean {
    const draft = this.newHighlight().trim();
    if (!draft) return true;
    if (draft.length > 80) {
      this.highlightError.set('O destaque por adicionar excede 80 caracteres.');
      return false;
    }
    if (this.highlights().length >= 6) {
      this.highlightError.set(
        'Já atingiu o limite de 6 destaques. Remova um destaque ou limpe o texto por adicionar antes de guardar.',
      );
      return false;
    }
    this.highlights.update((current) => [...current, draft]);
    this.newHighlight.set('');
    this.highlightError.set(null);
    return true;
  }

  private buildPublicProfilePayload(): SavePublicProfile {
    const v = this.profileForm.getRawValue();
    const trimOrNull = (value: string) => value.trim() || null;
    const payload: SavePublicProfile = {
      tagline: trimOrNull(v.tagline),
      about: trimOrNull(v.about),
      addressLine: trimOrNull(v.addressLine),
      postalCode: trimOrNull(v.postalCode),
      city: trimOrNull(v.city),
      phone: trimOrNull(v.phone),
      email: trimOrNull(v.email),
      openingHours: trimOrNull(v.openingHours),
      highlights: this.highlights(),
      showServices: v.showServices,
      showTeam: v.showTeam,
      showEquipment: v.showEquipment,
      showContacts: v.showContacts,
      showPrices: v.showPrices,
      version: this.profileVersion,
    };
    if (v.pagePublishedMode === 'published') payload.pagePublished = true;
    else if (v.pagePublishedMode === 'hidden') payload.pagePublished = false;
    return payload;
  }

  // Mirrors the backend invariant: pre-intake needs a privacy notice in the same save.
  private syncPreIntakeAvailability(): void {
    const control = this.form.controls.preIntakeEnabled;
    const hasNotice = this.form.controls.privacyNotice.value.trim().length > 0;
    if (!hasNotice) {
      if (control.enabled) control.disable({ emitEvent: false });
      if (control.value) control.setValue(false, { emitEvent: false });
    } else if (control.disabled) {
      control.enable({ emitEvent: false });
    }
  }

  protected toggle(id: string): void {
    this.rulesDraftRev++;
    const next = new Set(this.selected());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.selected.set(next);
  }

  protected editHours(person: { id: string; name: string }): void {
    this.editing.set({ ...person, active: true });
  }

  protected async refreshReadiness(): Promise<void> {
    const op = this.readinessLoadOp.begin();
    this.readinessState.set('loading');
    try {
      const result = await firstValueFrom(this.api.readiness());
      if (!op.current()) return;
      this.readiness.set(result);
      this.readinessState.set('loaded');
    } catch {
      if (!op.current()) return;
      this.readiness.set(null);
      this.readinessState.set('error');
    } finally {
      if (op.ownsBusy() && this.readinessState() === 'loading') {
        this.readinessState.set('error');
      }
    }
  }

  protected async fixQualityItem(item: QualityItem): Promise<void> {
    const fix = item.fix;
    if (!fix?.tab) return;
    await this.selectTab(fix.tab);
    if (this.destroyRef.destroyed || !fix.anchor) return;
    // Wait until Angular removes [hidden] from the target panel before scrolling and focusing.
    afterNextRender(
      () => {
        if (this.destroyRef.destroyed) return;
        const element = document.getElementById(fix.anchor!);
        if (!element) return;
        element.scrollIntoView?.({ block: 'center' });
        if (element instanceof HTMLElement) element.focus({ preventScroll: true });
      },
      { injector: this.injector },
    );
  }

  protected async copy(url: string): Promise<void> {
    this.resetCopyFeedback();
    if (!navigator.clipboard?.writeText) {
      this.copyError.set(
        'Não foi possível copiar automaticamente. Selecione e copie o link manualmente.',
      );
      return;
    }
    try {
      await navigator.clipboard.writeText(url);
      this.copied.set(true);
      this.copyResetTimer = setTimeout(() => {
        if (this.destroyRef.destroyed) return;
        this.copied.set(false);
        this.copyResetTimer = null;
      }, 4000);
    } catch {
      this.copyError.set(
        'Não foi possível copiar o link. Selecione e copie o endereço manualmente.',
      );
    }
  }

  private pageVisibleWith(override: boolean | null, enabled: boolean): boolean {
    return override === null ? enabled : override;
  }

  private pageCurrentlyVisible(): boolean {
    return this.pageVisibleWith(this.savedPagePublished(), this.saved()?.enabled ?? false);
  }

  private needsPublishConfirm(kind: 'settings' | 'profile'): boolean {
    if (this.qualityMissingTitles().length === 0) return false;
    const override = this.savedPagePublished();
    let willBeVisible: boolean;
    if (kind === 'settings') {
      willBeVisible = this.pageVisibleWith(override, this.form.controls.enabled.value);
    } else {
      const mode = this.profileForm.controls.pagePublishedMode.value;
      const enabled = this.saved()?.enabled ?? false;
      willBeVisible =
        mode === 'published'
          ? true
          : mode === 'hidden'
            ? false
            : this.pageVisibleWith(override, enabled);
    }
    return willBeVisible && !this.pageCurrentlyVisible();
  }

  protected confirmPublish(): void {
    const kind = this.qualityConfirm();
    this.qualityConfirm.set(null);
    if (kind === 'settings') void this.performSettingsSave();
    else if (kind === 'profile') void this.performProfileSave();
  }

  protected save(): void {
    if (this.settingsSaveDisabled()) return;
    if (this.needsPublishConfirm('settings')) {
      this.qualityConfirm.set('settings');
      return;
    }
    void this.performSettingsSave();
  }

  private async performSettingsSave(): Promise<void> {
    const op = this.settingsSaveOp.begin();
    this.saving.set(true);
    this.error.set(null);
    this.settingsStale.set(false);
    this.notice.set(null);
    const draftRev = this.rulesDraftRev;
    const value = this.form.getRawValue();
    const submittedServiceIds = [...this.selected()];
    try {
      const result = await firstValueFrom(
        this.api.saveSettings({
          ...value,
          intro: value.intro.trim() || null,
          privacyNotice: value.privacyNotice.trim(),
          serviceIds: submittedServiceIds,
          version: this.version,
        }),
      );
      if (!op.current()) return;
      this.version = result.version;
      this.saved.set({ slug: result.slug, enabled: result.enabled });
      this.savedIntro.set((result.intro ?? '').trim());
      this.savedServiceIds.set(new Set(result.serviceIds ?? submittedServiceIds));
      this.settingsLoaded.set(true);
      this.resetCopyFeedback();
      if (this.rulesDraftRev !== draftRev) {
        this.form.markAsDirty();
        this.notice.set(NEWER_EDITS_NOTICE);
        return;
      }
      this.form.controls.preIntakeEnabled.setValue(result.preIntakeEnabled ?? false);
      this.syncPreIntakeAvailability();
      this.form.markAsPristine();
      this.notice.set(
        result.enabled
          ? 'Guardado. A página de marcação está ativa.'
          : 'Guardado. A marcação online está inativa.',
      );
    } catch (error) {
      if (!op.current()) return;
      if (error instanceof HttpErrorResponse && error.status === 412) {
        this.settingsStale.set(true);
      }
      this.error.set(errorMessage(error));
    } finally {
      if (op.ownsBusy()) this.saving.set(false);
    }
  }
}
