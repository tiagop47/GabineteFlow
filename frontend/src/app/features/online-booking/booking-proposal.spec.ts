import { TestBed } from '@angular/core/testing';
import { BookingProposal } from './booking-proposal';

describe('BookingProposal', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [BookingProposal],
    });
  });

  it('mostra horário proposto, pedido original, prazo e ações no modo portal', () => {
    const fixture = TestBed.createComponent(BookingProposal);
    const accepted = vi.fn();
    const declined = vi.fn();
    fixture.componentRef.setInput('mode', 'portal');
    fixture.componentRef.setInput('serviceName', 'Avaliação');
    fixture.componentRef.setInput('practitionerName', 'Ana Silva');
    fixture.componentRef.setInput('originalStartsAt', '2026-07-10T09:00:00Z');
    fixture.componentRef.setInput('proposedStartsAt', '2026-07-11T13:00:00Z');
    fixture.componentRef.setInput('proposedEndsAt', '2026-07-11T13:30:00Z');
    fixture.componentRef.setInput('expiresAt', '2026-07-10T17:00:00Z');
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentInstance.accepted.subscribe(accepted);
    fixture.componentInstance.declined.subscribe(declined);
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Novo horário proposto');
    expect(root.textContent).toContain('Avaliação');
    expect(root.textContent).toContain('Ana Silva');
    expect(root.textContent).toContain('14:00 – 14:30');
    expect(root.textContent).toContain('10:00');
    expect(root.textContent).toContain('Responder até');
    expect(root.textContent).toContain('18:00');

    const buttons = Array.from(root.querySelectorAll('button'));
    expect(buttons.map((b) => b.textContent?.trim())).toEqual(['Aceitar horário', 'Recusar']);
    buttons[0].click();
    buttons[1].click();
    expect(accepted).toHaveBeenCalledTimes(1);
    expect(declined).toHaveBeenCalledTimes(1);
  });

  it('desativa ambas as ações e assinala estado ocupado durante mutação', () => {
    const fixture = TestBed.createComponent(BookingProposal);
    fixture.componentRef.setInput('mode', 'portal');
    fixture.componentRef.setInput('originalStartsAt', '2026-07-10T09:00:00Z');
    fixture.componentRef.setInput('proposedStartsAt', '2026-07-11T13:00:00Z');
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.componentRef.setInput('busyAction', 'accept');
    fixture.detectChanges();

    const buttons = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
    expect(buttons[0].textContent?.trim()).toBe('A aceitar…');
    expect(buttons[0].disabled).toBe(true);
    expect(buttons[0].getAttribute('aria-busy')).toBe('true');
    expect(buttons[1].disabled).toBe(true);
  });

  it('mostra resumo compacto com aviso de reserva na fila da receção sem botões de portal', () => {
    const fixture = TestBed.createComponent(BookingProposal);
    fixture.componentRef.setInput('mode', 'reception');
    fixture.componentRef.setInput('originalStartsAt', '2026-07-10T09:00:00Z');
    fixture.componentRef.setInput('proposedStartsAt', '2026-07-11T13:00:00Z');
    fixture.componentRef.setInput('proposedEndsAt', '2026-07-11T13:30:00Z');
    fixture.componentRef.setInput('expiresAt', '2026-07-10T17:00:00Z');
    fixture.componentRef.setInput('timeZone', 'Europe/Lisbon');
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Proposta enviada');
    expect(root.textContent).toContain('14:00 – 14:30');
    expect(root.textContent).toContain('Válida até');
    expect(root.textContent).toContain('A vaga só fica reservada quando o cliente aceitar.');
    expect(root.querySelectorAll('button')).toHaveLength(0);
  });
});
