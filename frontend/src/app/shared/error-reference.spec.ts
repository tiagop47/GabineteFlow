import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ErrorReference } from './error-reference';

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ErrorReference],
  template: `<gf-error-reference [reference]="ref()" />`,
})
class Host {
  readonly ref = signal<string | null>(null);
}

describe('ErrorReference', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('não renderiza ação quando não existe referência', () => {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('button')).toBeNull();
  });

  it('oculta a referência técnica atrás de «Copiar referência» e copia para a área de transferência', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText },
    });
    const ref = '0HM0000000001:00000001';
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.ref.set(ref);
    fixture.detectChanges();

    const button = fixture.nativeElement.querySelector('button') as HTMLButtonElement;
    expect(button.textContent?.trim()).toBe('Copiar referência');
    expect(button.getAttribute('aria-label')).toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain(ref);
    const liveStatus = fixture.nativeElement.querySelector('[role=status]') as HTMLElement | null;
    expect(liveStatus).not.toBeNull();
    expect(liveStatus?.textContent?.trim()).toBe('');

    button.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(writeText).toHaveBeenCalledWith(ref);
    expect(button.textContent?.trim()).toBe('Referência copiada');
    expect(button.getAttribute('aria-label')).toBeNull();
    expect(fixture.nativeElement.querySelector('[role=status]')?.textContent).toContain(
      'Referência copiada.',
    );

    // Changing reference resets the copied confirmation while keeping the live region mounted.
    fixture.componentInstance.ref.set('0HM0000000001:00000002');
    fixture.detectChanges();
    expect(button.textContent?.trim()).toBe('Copiar referência');
    expect(fixture.nativeElement.querySelector('[role=status]')?.textContent?.trim()).toBe('');
  });

  it('mostra a referência como recurso quando a área de transferência falha', async () => {
    const writeText = vi.fn().mockRejectedValue(new Error('denied'));
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText },
    });
    const ref = '0HM0000000001:00000009';
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.ref.set(ref);
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('button') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('[role=status]')?.textContent).toContain(ref);
  });
});
