import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { Session } from '../../core/auth';
import { SmsBalance, SmsBalanceView } from './sms-balance';

const endpoint = '/api/communications/sms-balance/refresh';
const unknown: SmsBalanceView = {
  smsCreditsAvailable: null,
  smsBalanceReadAt: null,
  smsBalanceCheckedAt: null,
  smsBalanceStatus: 'desconhecido',
  smsBalanceMessage: 'Ainda não foi possível ler o saldo de SMS na uSendit.',
};

function open(balance: SmsBalanceView, ready = true) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: Session, useValue: { timeZone: () => 'Europe/Lisbon' } },
    ],
  });
  const fixture = TestBed.createComponent(SmsBalance);
  fixture.componentRef.setInput('initialBalance', balance);
  fixture.componentRef.setInput('ready', ready);
  fixture.detectChanges();
  return {
    fixture,
    http: TestBed.inject(HttpTestingController),
    card: fixture.nativeElement as HTMLElement,
  };
}

describe('Créditos SMS', () => {
  it('indica quando pode repetir uma atualização adiada', async () => {
    const { card, fixture, http } = open(unknown);
    http.expectOne({ method: 'POST', url: endpoint }).flush({
      ...unknown,
      smsCreditsAvailable: 45,
      smsBalanceStatus: 'ok',
      refreshDeferred: true,
      nextRefreshAt: '2026-07-14T09:32:00Z',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(card.textContent).toContain('Atualizado há pouco; pode atualizar às 10:32');
  });

  it('consulta a leitura em curso até mostrar o saldo gravado sem repetir o POST', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    try {
      const { card, fixture, http } = open(unknown);
      http.expectOne({ method: 'POST', url: endpoint }).flush({
        ...unknown,
        refreshDeferred: true,
        refreshInProgress: true,
      });
      await vi.advanceTimersByTimeAsync(1_000);
      fixture.detectChanges();
      expect(card.textContent).toContain('Leitura de saldo em curso');
      http.expectNone(endpoint);
      http.expectOne({ method: 'GET', url: '/api/communications/sms-balance' }).flush({
        ...unknown,
        smsCreditsAvailable: 32,
        smsBalanceReadAt: new Date().toISOString(),
        smsBalanceStatus: 'ok',
      });
      await vi.advanceTimersByTimeAsync(0);
      fixture.detectChanges();
      expect(card.textContent).toContain('32');
      expect(card.textContent).not.toContain('Leitura de saldo em curso');
      fixture.destroy();
      http.verify();
    } finally {
      vi.useRealTimers();
    }
  });

  it('atualiza ao abrir com leitura antiga e mostra zero quando confirmado', async () => {
    const old = new Date(Date.now() - 3 * 60_000).toISOString();
    const { card, fixture, http } = open({
      ...unknown,
      smsCreditsAvailable: 45,
      smsBalanceStatus: 'ok',
      smsBalanceReadAt: old,
      smsBalanceCheckedAt: old,
    });

    expect(card.textContent).toContain('Lido há 3 min');
    expect(card.querySelector('button')?.disabled).toBe(true);
    expect(card.textContent).toContain('A atualizar…');
    const request = http.expectOne({ method: 'POST', url: endpoint });
    const now = new Date().toISOString();
    request.flush({
      ...unknown,
      smsCreditsAvailable: 0,
      smsBalanceStatus: 'ok',
      smsBalanceReadAt: now,
      smsBalanceCheckedAt: now,
    });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(card.querySelector('[role="status"] span')?.textContent).toBe('0');
    expect(card.textContent).toContain('Lido há 0 min');
    expect(card.querySelector('button')?.disabled).toBe(false);
    http.verify();
  });

  it('identifica o valor como último saldo conhecido e mostra a data quando a leitura falha', async () => {
    const { card, fixture, http } = open({
      ...unknown,
      smsCreditsAvailable: 45,
      smsBalanceStatus: 'ok',
      smsBalanceReadAt: new Date().toISOString(),
      smsBalanceCheckedAt: new Date().toISOString(),
    });
    http.expectNone(endpoint);
    const update = card.querySelector('button')!;
    expect(update.textContent).toContain('Atualizar saldo');
    update.click();
    const request = http.expectOne({ method: 'POST', url: endpoint });
    request.flush({
      ...unknown,
      smsCreditsAvailable: 45,
      smsBalanceReadAt: '2026-07-14T09:30:00Z',
      smsBalanceCheckedAt: new Date().toISOString(),
      smsBalanceStatus: 'falhou',
      smsBalanceMessage: 'Não foi possível atualizar o saldo de SMS.',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(card.textContent).toContain('45');
    expect(card.textContent).toContain('Último saldo conhecido de 14/07/2026 às 10:30');
    expect(card.querySelector('[role="alert"]')?.textContent).toContain(
      'Não foi possível atualizar o saldo de SMS.',
    );
    http.verify();
  });

  it('mostra o dia da última leitura quando já passou a meia-noite no gabinete', () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-07-14T23:05:00Z'));
    try {
      const { card } = open(
        {
          ...unknown,
          smsCreditsAvailable: 45,
          smsBalanceStatus: 'ok',
          smsBalanceReadAt: '2026-07-14T22:30:00Z',
        },
        false,
      );
      expect(card.textContent).toContain('Lido em 14/07/2026 às 23:30');
    } finally {
      vi.useRealTimers();
    }
  });

  it('permite nova tentativa depois de falhar sem mostrar o erro bruto do pedido', async () => {
    const { card, fixture, http } = open(unknown);
    expect(card.textContent).toContain('Saldo desconhecido');
    http.expectOne(endpoint).flush('synthetic@example.invalid', {
      status: 500,
      statusText: 'Server error',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(card.textContent).toContain('Tente novamente.');
    expect(card.textContent).not.toContain('synthetic@example.invalid');
    card.querySelector('button')!.click();
    http.expectOne(endpoint).flush(unknown);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(card.querySelector('[role="alert"]')).toBeNull();
    http.verify();
  });

  it('mostra o saldo desconhecido sem fazer pedidos quando o canal está inativo', () => {
    const { card, http } = open(unknown, false);
    expect(card.textContent).toContain('Saldo desconhecido');
    expect(card.textContent).toContain('Disponível quando o canal SMS estiver ativo.');
    expect(card.querySelector('button')).toBeNull();
    http.expectNone(endpoint);
  });
});
