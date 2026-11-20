import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ClinicApi } from '../../core/clinic-api';
import { errorMessage } from '../../core/errors';
import { XdContactIssue } from '../../core/models';

const explanations: Record<XdContactIssue['issue'], string> = {
  Conflict: 'Mudou nos dois lados. Escolha o contacto certo.',
  WriteLost:
    'A alteração feita aqui foi desfeita no XD, provavelmente por a ficha estar aberta lá quando foi gravada.',
  NotWritable:
    'O campo «Móveis» do XD tem outro número (por exemplo, um fixo) que não foi apagado.',
};

/** Contacts the app must not decide alone. Hidden when there is nothing to review. */
@Component({
  selector: 'gf-xd-contact-issues',
  imports: [RouterLink],
  templateUrl: './xd-contact-issues.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class XdContactIssues {
  readonly refresh = input(0);
  readonly resolved = output<void>();
  private readonly api = inject(ClinicApi);
  protected readonly issues = signal<XdContactIssue[]>([]);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly explanation = (issue: XdContactIssue) => explanations[issue.issue];
  protected readonly fieldName = (issue: XdContactIssue) =>
    issue.field === 'Phone' ? 'Telemóvel' : 'Email';

  constructor() {
    effect(() => {
      this.refresh();
      void this.load();
    });
  }

  private async load(): Promise<void> {
    try {
      this.issues.set(await firstValueFrom(this.api.xdContactIssues()));
      this.error.set('');
    } catch (error) {
      this.error.set(errorMessage(error));
    }
  }

  protected async resolve(issue: XdContactIssue, useXd: boolean): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        issue.version != null
          ? this.api.resolveXdContactIssue(issue.id, useXd, issue.version)
          : this.api.resolveXdContactIssue(issue.id, useXd),
      );
      await this.load();
      this.resolved.emit();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
