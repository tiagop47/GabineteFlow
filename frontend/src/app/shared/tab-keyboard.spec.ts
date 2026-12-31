import { nextRovingTabIndex } from './tab-keyboard';

function key(name: string): KeyboardEvent {
  return new KeyboardEvent('keydown', { key: name, cancelable: true });
}

describe('nextRovingTabIndex', () => {
  it('move com as setas e volta à volta nas pontas', () => {
    const right = key('ArrowRight');
    expect(nextRovingTabIndex(right, 3, 0)).toBe(1);
    expect(right.defaultPrevented).toBe(true);
    expect(nextRovingTabIndex(key('ArrowRight'), 3, 2)).toBe(0);
    expect(nextRovingTabIndex(key('ArrowLeft'), 3, 0)).toBe(2);
    expect(nextRovingTabIndex(key('ArrowLeft'), 3, 1)).toBe(0);
  });

  it('salta para a primeira e última posição com Home e End', () => {
    const home = key('Home');
    expect(nextRovingTabIndex(home, 3, 2)).toBe(0);
    expect(home.defaultPrevented).toBe(true);
    expect(nextRovingTabIndex(key('End'), 3, 0)).toBe(2);
  });

  it('ignora outras teclas sem impedir a ação por defeito', () => {
    const enter = key('Enter');
    const tab = key('Tab');
    expect(nextRovingTabIndex(enter, 3, 0)).toBeNull();
    expect(nextRovingTabIndex(tab, 3, 0)).toBeNull();
    expect(enter.defaultPrevented).toBe(false);
    expect(tab.defaultPrevented).toBe(false);
  });

  it('não calcula índice sem itens', () => {
    expect(nextRovingTabIndex(key('ArrowRight'), 0, 0)).toBeNull();
    expect(nextRovingTabIndex(key('End'), 0, 0)).toBeNull();
  });
});
