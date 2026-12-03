import { TestBed } from '@angular/core/testing';
import { Pagination } from './pagination';

describe('Pagination', () => {
  function render(page: number, totalCount: number) {
    const fixture = TestBed.createComponent(Pagination);
    fixture.componentRef.setInput('page', page);
    fixture.componentRef.setInput('totalCount', totalCount);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    return {
      text: element.textContent!.replace(/\s+/g, ' ').trim(),
      buttons: Array.from(element.querySelectorAll('button')),
    };
  }

  it('mostra só o total quando há uma única página', () => {
    const { text, buttons } = render(1, 2);
    expect(text).toBe('2 registos');
    expect(buttons).toHaveLength(0);
    expect(render(1, 1).text).toBe('1 registo');
  });

  it('mostra a navegação quando há várias páginas', () => {
    const { text, buttons } = render(1, 11);
    expect(text).toContain('11 registos · Página 1 de 2');
    expect(buttons.map((button) => button.disabled)).toEqual([true, false]);
  });

  it('mantém o regresso quando a página atual deixou de existir', () => {
    const { buttons } = render(2, 3);
    expect(buttons.map((button) => button.disabled)).toEqual([false, true]);
  });

  it('mantém a classe .pagination para a margem, a quebra e o esquema de telefone', () => {
    const fixture = TestBed.createComponent(Pagination);
    fixture.componentRef.setInput('page', 1);
    fixture.componentRef.setInput('totalCount', 11);
    fixture.detectChanges();
    const nav = (fixture.nativeElement as HTMLElement).querySelector('nav')!;
    expect(nav.classList.contains('pagination')).toBe(true);
  });
});
