import { UiButton, UiCard } from '../../shared/ui/primitives';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { XdContactIssue } from '../../core/models';
import { Icon } from '../../shared/icon';

const explanations: Record<XdContactIssue['issue'], string> = {
  Conflict: 'Mudou nos dois lados. Escolha o contacto certo.',
  WriteLost:
    'A alteração feita aqui foi desfeita no XD, provavelmente por a ficha estar aberta lá quando foi gravada.',
  NotWritable:
    'O campo «Móveis» do XD tem outro número (por exemplo, um fixo) que não foi apagado.',
};

/** Contacts the app must not decide alone. Hidden when there is nothing to review and no error. */
@Component({
  selector: 'gf-xd-contact-issues',
  imports: [UiButton, UiCard, RouterLink, Icon],
  templateUrl: './xd-contact-issues.html',
  styleUrls: ['./xd-contact-issues.css'],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class XdContactIssues {
  readonly refresh = input(0);
  readonly resolved = output<void>();
  private readonly api = inject(ClinicApi);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly issues = signal<XdContactIssue[]>([]);
  protected readonly loading = signal(false);
  protected readonly retryingLoad = signal(false);
  protected readonly busy = signal(false);
  protected readonly resolving = signal<{ id: string; useXd: boolean } | null>(null);
  protected readonly loadError = signal('');
  protected readonly resolveError = signal('');
  protected readonly showSection = computed(
    () =>
      this.issues().length > 0 ||
      !!this.loadError() ||
      !!this.resolveError() ||
      this.retryingLoad(),
  );
  protected readonly explanation = (issue: XdContactIssue) => explanations[issue.issue];
  protected readonly fieldName = (issue: XdContactIssue) =>
    issue.field === 'Phone' ? 'Telemóvel' : 'Email';

  private destroyed = false;
  private loadSeq = 0;
  private loadSub: Subscription | null = null;
  private resolveSub: Subscription | null = null;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
      this.loadSub?.unsubscribe();
      this.resolveSub?.unsubscribe();
    });

    effect(() => {
      this.refresh();
      void this.load();
    });
  }

  protected resolveLabel(issue: XdContactIssue, useXd: boolean): string {
    const active = this.resolving();
    if (active?.id === issue.id && active.useXd === useXd) return 'A guardar…';
    return useXd ? 'Substituir na ficha' : 'Manter o da ficha';
  }

  protected retryLoad(): void {
    if (this.loading() || this.busy()) return;
    void this.load({ isRetry: true });
  }

  private load(options: { keepResolveError?: boolean; isRetry?: boolean } = {}): Promise<void> {
    this.loadSub?.unsubscribe();
    const seq = ++this.loadSeq;
    this.loading.set(true);
    if (options.isRetry) this.retryingLoad.set(true);
    this.loadError.set('');
    if (!options.keepResolveError) this.resolveError.set('');

    return new Promise<void>((resolve) => {
      this.loadSub = this.api.xdContactIssues().subscribe({
        next: (items) => {
          if (this.destroyed || seq !== this.loadSeq) {
            resolve();
            return;
          }
          this.issues.set(items);
          this.loadError.set('');
          this.loading.set(false);
          this.retryingLoad.set(false);
          resolve();
        },
        error: (error) => {
          if (this.destroyed || seq !== this.loadSeq) {
            resolve();
            return;
          }
          this.loadError.set(errorMessage(error));
          this.loading.set(false);
          this.retryingLoad.set(false);
          resolve();
        },
      });
      // A superseded or destroyed GET must still release callers waiting on load().
      this.loadSub.add(() => resolve());
    });
  }

  protected resolve(issue: XdContactIssue, useXd: boolean): Promise<void> {
    if (this.busy() || this.loading()) return Promise.resolve();
    // Prevent an older in-flight GET from overwriting this resolution's state.
    this.loadSub?.unsubscribe();
    this.loadSeq++;
    this.busy.set(true);
    this.resolving.set({ id: issue.id, useXd });
    this.resolveError.set('');
    this.loadError.set('');
    this.resolveSub?.unsubscribe();

    return new Promise<void>((done) => {
      const request =
        issue.version != null
          ? this.api.resolveXdContactIssue(issue.id, useXd, issue.version)
          : this.api.resolveXdContactIssue(issue.id, useXd);

      this.resolveSub = request.subscribe({
        next: () => {
          if (this.destroyed) {
            done();
            return;
          }
          void this.load().then(() => {
            if (!this.destroyed) {
              this.busy.set(false);
              this.resolving.set(null);
              this.resolved.emit();
            }
            done();
          });
        },
        error: (error) => {
          if (this.destroyed) {
            done();
            return;
          }
          const status = error instanceof HttpErrorResponse ? error.status : null;
          const finish = () => {
            if (!this.destroyed) {
              this.busy.set(false);
              this.resolving.set(null);
            }
            done();
          };
          if (status === 412) {
            this.resolveError.set(
              'Este contacto foi alterado por outra pessoa. A lista foi atualizada — reveja os valores atuais e escolha novamente.',
            );
            void this.load({ keepResolveError: true }).then(finish);
            return;
          }
          if (status === null || status === 0 || status === 408 || status >= 500) {
            this.resolveError.set(
              'Não foi possível confirmar se a escolha foi guardada. A lista foi atualizada — reveja os valores atuais antes de escolher novamente.',
            );
            void this.load({ keepResolveError: true }).then(finish);
            return;
          }
          this.resolveError.set(errorMessage(error));
          if (status === 404 || status === 409) {
            void this.load({ keepResolveError: true }).then(finish);
            return;
          }
          finish();
        },
      });
    });
  }
}
