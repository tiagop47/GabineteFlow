import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ListPages, paged } from './paged';

const numbers = (count: number) => Array.from({ length: count }, (_, i) => i + 1);

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ListPages],
  template: `<gf-list-pages [list]="list" label="Teste" />`,
})
class Host {
  readonly rows = signal(numbers(25));
  readonly filter = signal('a');
  readonly list = paged(() => this.rows(), {
    wide: 10,
    compact: 4,
    resetWhen: () => this.filter(),
  });
}

describe('paged', () => {
  const screen = (matches: boolean) =>
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches, addEventListener: vi.fn(), removeEventListener: vi.fn() })),
    );

  afterEach(() => vi.unstubAllGlobals());

  function start() {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    return fixture;
  }

  it('shows one page at a time, with fewer rows on a phone', () => {
    screen(false);
    const wide = start().componentInstance.list;
    expect(wide.items()).toEqual(numbers(10));
    wide.go(3);
    expect(wide.items()).toEqual([21, 22, 23, 24, 25]);

    screen(true);
    expect(start().componentInstance.list.items()).toEqual(numbers(4));
  });

  it('never stays on a page that no longer exists', () => {
    screen(false);
    const host = start().componentInstance;
    host.list.go(3);
    host.rows.set(numbers(12));
    expect(host.list.page()).toBe(2);
    expect(host.list.items()).toEqual([11, 12]);
    host.rows.set([]);
    expect(host.list.page()).toBe(1);
    expect(host.list.items()).toEqual([]);
  });

  it('keeps the page when the data refreshes and restarts when the filter changes', () => {
    screen(false);
    const fixture = start();
    const host = fixture.componentInstance;
    host.list.go(2);
    host.rows.set(numbers(25));
    fixture.detectChanges();
    expect(host.list.page()).toBe(2);
    host.filter.set('b');
    fixture.detectChanges();
    expect(host.list.page()).toBe(1);
  });

  it('hides the controls while the list fits one page', () => {
    screen(false);
    const fixture = start();
    expect(fixture.nativeElement.querySelector('nav')).not.toBeNull();
    fixture.componentInstance.rows.set(numbers(10));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('nav')).toBeNull();
  });
});
