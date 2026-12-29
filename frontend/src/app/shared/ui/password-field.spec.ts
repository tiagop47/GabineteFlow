import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { PasswordField } from './password-field';
import { UiField } from './primitives';

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, PasswordField, UiField],
  template: `
    <form (submit)="$event.preventDefault()">
      <label for="pw-input">Palavra-passe</label>
      <gf-password-field [disabled]="disabled()">
        <input id="pw-input" gfField type="password" [formControl]="control" />
      </gf-password-field>
      <button type="submit">Submeter</button>
    </form>
  `,
})
class PasswordFieldHost {
  readonly control = new FormControl('', { nonNullable: true });
  readonly disabled = signal(false);
}

describe('Campo de palavra-passe partilhado', () => {
  it('inicia oculto com espaço para o botão de 44px e alterna a visibilidade ao clicar', () => {
    const fixture = TestBed.createComponent(PasswordFieldHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const input = host.querySelector<HTMLInputElement>('#pw-input')!;
    const toggle = host.querySelector<HTMLButtonElement>(
      'button[aria-label="Mostrar palavra-passe"]',
    )!;

    expect(input.type).toBe('password');
    expect(input.classList.contains('pr-12')).toBe(true);
    expect(toggle.type).toBe('button');
    expect(toggle.classList.contains('min-h-11')).toBe(true);
    expect(toggle.classList.contains('min-w-11')).toBe(true);
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
    expect(toggle.hasAttribute('title')).toBe(false);

    toggle.click();
    fixture.detectChanges();
    expect(input.type).toBe('text');
    expect(toggle.getAttribute('aria-pressed')).toBe('true');
    expect(toggle.getAttribute('aria-label')).toBe('Mostrar palavra-passe');
    expect(toggle.hasAttribute('title')).toBe(false);

    toggle.click();
    fixture.detectChanges();
    expect(input.type).toBe('password');
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
    expect(toggle.getAttribute('aria-label')).toBe('Mostrar palavra-passe');
    expect(toggle.hasAttribute('title')).toBe(false);
  });

  it('volta a ocultar a palavra-passe quando o controlo é reposto', () => {
    const fixture = TestBed.createComponent(PasswordFieldHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const input = host.querySelector<HTMLInputElement>('#pw-input')!;
    const toggle = host.querySelector<HTMLButtonElement>(
      'button[aria-label="Mostrar palavra-passe"]',
    )!;

    toggle.click();
    fixture.detectChanges();
    expect(input.type).toBe('text');

    fixture.componentInstance.control.reset();
    fixture.detectChanges();
    expect(input.type).toBe('password');
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
  });

  it('não permite alternar a visibilidade quando o campo está desativado', () => {
    const fixture = TestBed.createComponent(PasswordFieldHost);
    fixture.componentInstance.disabled.set(true);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const input = host.querySelector<HTMLInputElement>('#pw-input')!;
    const toggle = host.querySelector<HTMLButtonElement>(
      'button[aria-label="Mostrar palavra-passe"]',
    )!;

    expect(toggle.disabled).toBe(true);
    toggle.click();
    fixture.detectChanges();
    expect(input.type).toBe('password');
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
  });

  it('volta a ocultar a palavra-passe ao submeter o formulário', () => {
    const fixture = TestBed.createComponent(PasswordFieldHost);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    const input = host.querySelector<HTMLInputElement>('#pw-input')!;
    const toggle = host.querySelector<HTMLButtonElement>(
      'button[aria-label="Mostrar palavra-passe"]',
    )!;
    const submit = host.querySelector<HTMLButtonElement>('button[type="submit"]')!;

    toggle.click();
    fixture.detectChanges();
    expect(input.type).toBe('text');
    expect(toggle.getAttribute('aria-pressed')).toBe('true');

    submit.click();
    fixture.detectChanges();
    expect(input.type).toBe('password');
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
  });
});
