import { arrangeAgendaEntries, CANCELLED_RAIL, placeAgendaEntries } from './agenda-layout';

describe('Disposição de marcações', () => {
  it('não oculta a marcação ativa quando uma cancelada ocupa visualmente o mesmo intervalo', () => {
    const entries = arrangeAgendaEntries([
      { id: 'cancelled', column: 2, row: 10, span: 3 },
      { id: 'active', column: 2, row: 10, span: 3 },
      { id: 'other-employee', column: 3, row: 10, span: 3 },
    ]);
    const active = entries.find((entry) => entry.id === 'active')!;
    const cancelled = entries.find((entry) => entry.id === 'cancelled')!;
    expect(active.lane).not.toBe(cancelled.lane);
    expect(active.lanes).toBe(2);
    expect(entries.find((entry) => entry.id === 'other-employee')!.lanes).toBe(1);
  });
  it('reutiliza a largura toda em intervalos adjacentes', () => {
    expect(
      arrangeAgendaEntries([
        { column: 2, row: 10, span: 2 },
        { column: 2, row: 12, span: 2 },
      ]).map((entry) => entry.lanes),
    ).toEqual([1, 1]);
  });
  describe('hora de uma marcação cancelada', () => {
    const slot = { column: 2, row: 42, span: 3 };
    const free = 100 - CANCELLED_RAIL;
    it('agrupa três canceladas sobrepostas sem estreitar os alvos nem perder marcações', () => {
      const placed = placeAgendaEntries([
        { ...slot, id: 'a', cancelled: true },
        { ...slot, id: 'b', row: 43, cancelled: true },
        { ...slot, id: 'c', row: 45, cancelled: true },
        { ...slot, id: 'later', row: 48, cancelled: true },
        { ...slot, id: 'other', column: 3, cancelled: true },
      ]);
      expect(placed).toHaveLength(3);
      const group = placed.find((entry) => entry.grouped)!;
      expect(group.grouped?.map((entry) => entry.id)).toEqual(['a', 'b', 'c']);
      expect([group.row, group.span, group.left, group.width]).toEqual([
        42,
        6,
        free,
        CANCELLED_RAIL,
      ]);
    });
    it('fica livre: a cancelada vai para a faixa da direita e não cobre o botão de marcar', () => {
      const [cancelled] = placeAgendaEntries([{ ...slot, id: 'old', cancelled: true }]);
      expect(cancelled.left).toBe(free);
      expect(cancelled.width).toBe(CANCELLED_RAIL);
    });
    it('mostra a nova marcação ao lado da cancelada, sem a esconder nem ser escondida', () => {
      const placed = placeAgendaEntries([
        { ...slot, id: 'old', cancelled: true },
        { ...slot, id: 'new', cancelled: false },
      ]);
      const fresh = placed.find((entry) => entry.id === 'new')!;
      const old = placed.find((entry) => entry.id === 'old')!;
      expect([fresh.left, fresh.width]).toEqual([0, free]);
      expect(old.left).toBe(fresh.left + fresh.width);
      expect(old.left + old.width).toBe(100);
    });
    it('conserva todas as canceladas da mesma hora, lado a lado na faixa', () => {
      const placed = placeAgendaEntries([
        { ...slot, id: 'first', cancelled: true },
        { ...slot, id: 'second', cancelled: true },
      ]);
      expect(placed.map((entry) => entry.width)).toEqual([CANCELLED_RAIL / 2, CANCELLED_RAIL / 2]);
      expect(placed.map((entry) => entry.left).sort()).toEqual([free, free + CANCELLED_RAIL / 2]);
    });
    it('marcações lado a lado partilham o mesmo espaço quando só uma toca na cancelada', () => {
      const placed = placeAgendaEntries([
        { column: 2, row: 40, span: 4, id: 'a', cancelled: false },
        { column: 2, row: 42, span: 4, id: 'b', cancelled: false },
        { column: 2, row: 45, span: 1, id: 'old', cancelled: true },
      ]);
      const a = placed.find((entry) => entry.id === 'a')!;
      const b = placed.find((entry) => entry.id === 'b')!;
      expect([a.left, a.width]).toEqual([0, free / 2]);
      expect([b.left, b.width]).toEqual([free / 2, free / 2]);
    });
    it('sem canceladas na mesma hora ou noutra coluna, a marcação usa a largura toda', () => {
      const placed = placeAgendaEntries([
        { ...slot, id: 'active', cancelled: false },
        { ...slot, column: 3, id: 'other-column', cancelled: true },
        { column: 2, row: 60, span: 2, id: 'later', cancelled: true },
      ]);
      const active = placed.find((entry) => entry.id === 'active')!;
      expect([active.left, active.width]).toEqual([0, 100]);
    });
  });
});
