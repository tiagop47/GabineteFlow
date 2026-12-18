import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { LoadError } from './load-error';

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [LoadError],
  template: `
    <gf-load-error [reference]="reference()" [busy]="busy()" (retry)="retries.set(retries() + 1)">
      Não foi possível carregar a agenda.
    </gf-load-error>
  `,
})
class Host {
  readonly reference = signal<string | null>(null);
  readonly busy = signal(false);
  readonly retries = signal(0);
}

function render(): { host: Host; root: HTMLElement; detect: () => void } {
  const fixture = TestBed.createComponent(Host);
  fixture.detectChanges();
  return {
    host: fixture.componentInstance,
    root: fixture.nativeElement,
    detect: () => fixture.detectChanges(),
  };
}

const retryButton = (root: HTMLElement) =>
  [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Tentar novamente')!;

describe('Erro de carregamento com nova tentativa', () => {
  it('anuncia a mensagem como alerta e repete o pedido ao tocar em «Tentar novamente»', () => {
    const { host, root } = render();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain(
      'Não foi possível carregar a agenda.',
    );
    retryButton(root).click();
    expect(host.retries()).toBe(1);
  });

  it('bloqueia a segunda tentativa enquanto a primeira decorre', () => {
    const { host, root, detect } = render();
    host.busy.set(true);
    detect();
    const button = root.querySelector('button')!;
    expect(button.disabled).toBe(true);
    expect(button.getAttribute('aria-busy')).toBe('true');
    expect(button.textContent?.trim()).toBe('A tentar…');
  });

  it('oferece a referência para o suporte só quando existe', () => {
    const { host, root, detect } = render();
    expect(root.textContent).not.toContain('Copiar referência');
    host.reference.set('GF-1234');
    detect();
    expect(root.textContent).toContain('Copiar referência');
  });
});
