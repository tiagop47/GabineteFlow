import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { PageHeader } from './page-header';

@Component({
  imports: [PageHeader],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<gf-page-header title="Clientes" [description]="description()">
    <button actions type="button">Novo cliente</button>
  </gf-page-header>`,
})
class Host {
  readonly description = signal<string | undefined>('Contactos e marcações.');
}

describe('PageHeader', () => {
  it('renders one h1, the description and projected actions', async () => {
    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelectorAll('h1').length).toBe(1);
    expect(element.querySelector('h1')?.textContent?.trim()).toBe('Clientes');
    expect(element.querySelector('p')?.textContent).toContain('Contactos e marcações.');
    expect(element.querySelector('button')?.textContent).toContain('Novo cliente');
  });

  it('omits the description paragraph when there is none', async () => {
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.description.set(undefined);
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('p')).toBeNull();
  });
});
