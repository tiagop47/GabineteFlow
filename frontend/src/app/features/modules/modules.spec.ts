import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/auth';
import { User } from '../../core/models';
import { Modules } from './modules';

function sessionUser(id: string): User {
  return {
    id,
    name: id,
    roles: [],
    clinicId: 'clinic',
    clinicName: 'Gabinete',
    timeZone: 'UTC',
  };
}

describe('Módulos da organização', () => {
  let user: ReturnType<typeof signal<User | null>>;
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    user = signal<User | null>(sessionUser('user-a'));
    TestBed.configureTestingModule({
      imports: [Modules],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: Session, useValue: { user } },
      ],
    });
  });
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('distingue falha de leitura de lista vazia e repete só a consulta', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/modules')
      .flush({ title: 'Indisponível' }, { status: 503, statusText: 'Service Unavailable' });
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Não foi possível verificar as licenças');
    expect(element.textContent).not.toContain('A verificar licenças…');
    const retry = Array.from(element.querySelectorAll('button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    );
    expect(retry).toBeDefined();

    retry!.click();
    fixture.detectChanges();
    http.expectOne('/api/modules').flush([
      { code: 'Communications', name: 'Comunicações', dependencies: [], licensed: true },
      { code: 'SmartScheduling', name: 'Agenda inteligente', dependencies: [], licensed: false },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toContain('Comunicações');
    expect(element.textContent).not.toContain('Não foi possível verificar as licenças');
    expect(element.textContent).toContain('Agenda inteligente');
    expect(user()?.activeModules).toEqual(['Communications']);
  });

  it('mantém a ação de nova tentativa no lugar durante a repetição', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    http.expectOne('/api/modules').flush(null, { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    const retry = Array.from(element.querySelectorAll('gf-alert button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    ) as HTMLButtonElement;
    expect(retry).toBeDefined();
    retry.click();
    fixture.detectChanges();

    // O alerta e o botão continuam montados enquanto a repetição está pendente.
    const pending = Array.from(element.querySelectorAll('gf-alert button')).find((button) =>
      button.textContent?.includes('A verificar…'),
    ) as HTMLButtonElement | undefined;
    expect(pending).toBeDefined();
    expect(pending!.disabled).toBe(true);
    expect(element.querySelectorAll('gf-skeleton')).toHaveLength(0);

    http.expectOne('/api/modules').flush(null, { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();
    const again = Array.from(element.querySelectorAll('gf-alert button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    ) as HTMLButtonElement;
    expect(again.disabled).toBe(false);
  });

  it('descarta a lista antiga quando a leitura falha', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http
      .expectOne('/api/modules')
      .flush([{ code: 'Communications', name: 'Comunicações', dependencies: [], licensed: true }]);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Comunicações');

    (fixture.componentInstance as unknown as { load(): void }).load();
    fixture.detectChanges();
    http.expectOne('/api/modules').flush(null, { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).not.toContain('Comunicações');
    expect(element.textContent).toContain('Não foi possível verificar as licenças');
  });

  it('não aplica licenças de uma resposta a uma sessão diferente', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const request = http.expectOne('/api/modules');
    user.set(sessionUser('user-b'));
    request.flush([{ code: 'Core', name: 'Base', dependencies: [], licensed: true }]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(user()?.id).toBe('user-b');
    expect(user()?.activeModules).toBeUndefined();
  });

  it('ignora uma resposta emitida antes de uma renovação da mesma sessão', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    const request = http.expectOne('/api/modules');
    // Same user id but a new session object: the context that issued the request is gone.
    user.set({ ...sessionUser('user-a') });
    request.flush([
      { code: 'Communications', name: 'Comunicações', dependencies: [], licensed: true },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).not.toContain('Comunicações');
    expect(user()?.activeModules).toBeUndefined();
  });

  it('ignora um erro tardio depois de mudar a sessão', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    const request = http.expectOne('/api/modules');
    user.set(sessionUser('user-b'));
    request.flush(null, { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).not.toContain('Sem módulos registados');
    expect(element.textContent).not.toContain('Não foi possível verificar as licenças');
    expect(element.querySelectorAll('gf-skeleton').length).toBeGreaterThan(0);
  });

  it('cancela o pedido anterior quando uma nova leitura começa', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/modules');
    (fixture.componentInstance as unknown as { load(): void }).load();
    fixture.detectChanges();

    // A primeira subscrição foi cancelada: só o pedido mais recente continua aberto.
    const open = http.match('/api/modules');
    expect(open).toHaveLength(1);
    open[0].flush([{ code: 'Core', name: 'Base', dependencies: [], licensed: true }]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Base');
  });

  it('cancela o pedido ao destruir a página', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const pending = TestBed.inject(HttpTestingController).expectOne('/api/modules');
    fixture.destroy();
    expect(pending.cancelled).toBe(true);
    TestBed.inject(HttpTestingController).expectNone('/api/modules');
  });

  it('move o foco para o resultado quando a repetição tem sucesso', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    http.expectOne('/api/modules').flush(null, { status: 500, statusText: 'Erro' });
    await fixture.whenStable();
    fixture.detectChanges();

    const retry = Array.from(element.querySelectorAll('gf-alert button')).find((button) =>
      button.textContent?.includes('Tentar novamente'),
    ) as HTMLButtonElement;
    retry.click();
    fixture.detectChanges();
    http
      .expectOne('/api/modules')
      .flush([{ code: 'Communications', name: 'Comunicações', dependencies: [], licensed: true }]);
    await fixture.whenStable();
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));

    expect(document.activeElement?.textContent).toContain('Licenças da organização');
  });

  it('mostra seis esqueletos enquanto verifica as licenças', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelectorAll('gf-skeleton')).toHaveLength(12);
    TestBed.inject(HttpTestingController).expectOne('/api/modules').flush([]);
    await fixture.whenStable();
  });

  it('apresenta a lista quando a leitura termina sem licenças registadas', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController).expectOne('/api/modules').flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).not.toContain('Não foi possível verificar as licenças');
    expect(element.textContent).not.toContain('A verificar licenças…');
    expect(element.textContent).toContain('Sem módulos registados');
  });

  it('apresenta descrições e traduz dependências técnicas para português', async () => {
    const fixture = TestBed.createComponent(Modules);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/modules')
      .flush([
        { code: 'Core', name: 'Base', dependencies: [], licensed: true },
        { code: 'OnlineBooking', name: 'Marcação online', dependencies: ['Core'], licensed: true },
        { code: 'Reports', name: 'Relatórios', dependencies: ['Core'], licensed: false },
      ]);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Marcação online');
    expect(element.textContent).toContain('Requer: Base');
    expect(element.textContent).not.toContain('Requer: Core');
    expect(element.textContent).toContain('Ativo');
    expect(element.textContent).toContain('Não subscrito');
    expect(element.textContent).toContain('Página pública de agendamento');
  });
});
