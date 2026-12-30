import { ElementRef, signal } from '@angular/core';
import { ONLINE_BOOKING_TABS, OnlineBookingTab } from './online-booking-settings-types';
import { OnlineBookingTabNavigation } from './online-booking-tab-navigation';

function rect(left: number, right: number, width = right - left): DOMRect {
  return { left, right, width, top: 0, bottom: 0, height: 0, x: left, y: 0, toJSON: () => ({}) };
}

function setup(active: OnlineBookingTab = 'marcacao') {
  const activeTab = signal<OnlineBookingTab>(active);
  const scroller = document.createElement('div');
  const buttons = ONLINE_BOOKING_TABS.map(() => {
    const button = document.createElement('button');
    document.body.appendChild(button);
    return new ElementRef<HTMLButtonElement>(button);
  });
  const nav = new OnlineBookingTabNavigation(
    ONLINE_BOOKING_TABS,
    activeTab,
    () => buttons,
    () => new ElementRef<HTMLDivElement>(scroller),
  );
  return { nav, activeTab, scroller, buttons };
}

function fakeScroller(left: number, right: number) {
  return {
    scrollLeft: 0,
    getBoundingClientRect: () => rect(left, right),
  } as unknown as HTMLDivElement;
}

function fakeButton(left: number, right: number) {
  return {
    getBoundingClientRect: () => rect(left, right),
  } as unknown as HTMLButtonElement;
}

describe('Navegação por teclado dos separadores', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('resolve setas, Home e End com wrap-around e ignora outras teclas', () => {
    const { nav } = setup();
    const press = (key: string, index = 0) =>
      nav.nextTab(new KeyboardEvent('keydown', { key, cancelable: true }), index);

    expect(press('ArrowRight')).toBe('servicos-equipa');
    expect(press('ArrowLeft', 3)).toBe('pagina-publica');
    expect(press('Home')).toBe('marcacao');
    expect(press('End')).toBe('novidades');
    expect(press('Tab')).toBeNull();
    expect(press('Enter')).toBeNull();
  });

  it('previne o comportamento por omissão só nas teclas de navegação', () => {
    const { nav } = setup();
    const handled = new KeyboardEvent('keydown', { key: 'ArrowRight', cancelable: true });
    nav.nextTab(handled, 0);
    expect(handled.defaultPrevented).toBe(true);
    const ignored = new KeyboardEvent('keydown', { key: 'a', cancelable: true });
    nav.nextTab(ignored, 0);
    expect(ignored.defaultPrevented).toBe(false);
  });

  it('move o foco para o botão do separador pedido', () => {
    const { nav, buttons } = setup();
    nav.focusButton('pagina-publica');
    expect(document.activeElement).toBe(buttons[2].nativeElement);
    nav.focusButton('marcacao');
    expect(document.activeElement).toBe(buttons[0].nativeElement);
  });

  it('revela o separador ativo dentro do scroll horizontal', () => {
    const activeTab = signal<OnlineBookingTab>('servicos-equipa');
    const scroller = fakeScroller(0, 100);
    const buttons = ONLINE_BOOKING_TABS.map(
      (_, index) =>
        new ElementRef<HTMLButtonElement>(index === 1 ? fakeButton(150, 200) : fakeButton(0, 50)),
    );
    const nav = new OnlineBookingTabNavigation(
      ONLINE_BOOKING_TABS,
      activeTab,
      () => buttons,
      () => new ElementRef<HTMLDivElement>(scroller),
    );

    nav.revealActiveTab();
    expect(scroller.scrollLeft).toBe(100);

    activeTab.set('marcacao');
    buttons[0].nativeElement.getBoundingClientRect = () => rect(-50, 0);
    scroller.scrollLeft = 0;
    nav.revealActiveTab();
    expect(scroller.scrollLeft).toBe(-50);
  });

  it('não mexe no scroll quando os retângulos ainda não têm medida', () => {
    const { nav, scroller } = setup();
    nav.revealActiveTab();
    expect(scroller.scrollLeft ?? 0).toBe(0);
  });
});
