import { TestBed } from '@angular/core/testing';
import { EMPTY, Subject } from 'rxjs';
import { PagedList } from './paged-list';
import { PagedResult } from './models';

describe('Listas paginadas', () => {
  let list: PagedList<string>;
  let replies: Subject<PagedResult<string>>[];
  const load = vi.fn();
  beforeEach(() => {
    vi.useFakeTimers();
    replies = [];
    load.mockReset().mockImplementation(() => {
      const reply = new Subject<PagedResult<string>>();
      replies.push(reply);
      return reply;
    });
    TestBed.configureTestingModule({});
    list = TestBed.runInInjectionContext(() => new PagedList<string>(load));
    TestBed.tick();
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.useRealTimers();
  });

  function reply(index: number, page: number, items = ['item']): void {
    replies[index].next({ items, page, pageSize: 10, totalCount: 25, totalPages: 3 });
  }

  it('limita a navegação às páginas existentes e substitui os registos em vez de acumular', () => {
    expect(load).toHaveBeenLastCalledWith('', 1, 10);
    reply(0, 1, ['primeira']);
    list.move(2);
    TestBed.tick();
    reply(1, 2, ['segunda']);
    expect(list.items()).toEqual(['segunda']);
    expect(list.totalCount()).toBe(25);
    list.move(0);
    list.move(4);
    TestBed.tick();
    expect(load).toHaveBeenCalledTimes(2);
  });

  it('volta à primeira página ao pesquisar e ignora respostas antigas', () => {
    reply(0, 1);
    list.move(2);
    TestBed.tick();
    list.query.setValue('Ana');
    vi.advanceTimersByTime(250);
    TestBed.tick();
    expect(load).toHaveBeenLastCalledWith('Ana', 1, 10);
    reply(2, 1, ['Ana']);
    reply(1, 2, ['resposta antiga']);
    expect(list.items()).toEqual(['Ana']);
    expect(list.page()).toBe(1);
  });

  it('deixa de carregar quando a leitura termina sem emitir resultados', () => {
    reply(0, 1, ['primeira']);
    load.mockReturnValueOnce(EMPTY);
    list.reload();
    TestBed.tick();
    expect(list.loading()).toBe(false);
    expect(list.error()).toBe('');
    expect(list.items()).toEqual(['primeira']);
  });

  it('atualiza a primeira página depois de criar sem acrescentar uma lista ilimitada', () => {
    reply(0, 1);
    list.move(2);
    TestBed.tick();
    reply(1, 2);
    list.reload(true);
    TestBed.tick();
    expect(load).toHaveBeenLastCalledWith('', 1, 10);
    reply(2, 1, ['novo']);
    expect(list.items()).toEqual(['novo']);
  });
});
