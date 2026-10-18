import { arrangeAgendaEntries } from './agenda-layout';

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
});
