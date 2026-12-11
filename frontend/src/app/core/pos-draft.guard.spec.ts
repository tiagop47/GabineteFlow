import { DraftDeparture } from './pos-draft.guard';

describe('DraftDeparture', () => {
  it('limpa a decisão pendente e executa teardown quando a navegação é cancelada', () => {
    const departure = new DraftDeparture();
    const onTeardown = vi.fn();

    const sub = departure.request(onTeardown).subscribe();
    expect(departure.pending()).toBe(true);

    sub.unsubscribe();
    expect(departure.pending()).toBe(false);
    expect(onTeardown).toHaveBeenCalledOnce();

    // A subsequent departure prompt starts fresh and responds normally.
    const nextAnswers: boolean[] = [];
    departure.request().subscribe((leave) => nextAnswers.push(leave));
    expect(departure.pending()).toBe(true);
    departure.answer(true);
    expect(departure.pending()).toBe(false);
    expect(nextAnswers).toEqual([true]);
  });
});
