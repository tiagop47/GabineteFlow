import { TestBed } from '@angular/core/testing';
import { SessionSync, SessionSyncEvent } from './session-sync';

function emit(payload: unknown): void {
  window.dispatchEvent(
    new StorageEvent('storage', {
      key: 'gabineteflow.session-event',
      newValue: typeof payload === 'string' ? payload : JSON.stringify(payload),
    }),
  );
}

describe('SessionSync', () => {
  function setup() {
    const sync = TestBed.inject(SessionSync);
    const events: SessionSyncEvent[] = [];
    sync.onEvent((event) => events.push(event));
    return { sync, events };
  }

  it('ignora JSON malformado, não-objetos e tipos desconhecidos', () => {
    const { events } = setup();
    emit('{isto não é json');
    emit('texto simples');
    emit(null);
    emit(42);
    emit({ id: 'x1', senderId: 'other-tab', type: 'explode' });
    emit({ senderId: 'other-tab', type: 'lock' });
    emit({ id: 'x2', type: 'lock' });
    expect(events).toEqual([]);
  });

  it.each([
    ['login sem userId', { type: 'login' }],
    ['login com userId vazio', { type: 'login', userId: '' }],
    ['login com userId não textual', { type: 'login', userId: 7 }],
    ['reauthenticated sem userId', { type: 'reauthenticated' }],
    ['signing-mode sem active', { type: 'signing-mode' }],
    ['signing-mode com active textual', { type: 'signing-mode', active: 'yes' }],
    [
      'default-establishment sem establishmentId',
      { type: 'default-establishment' },
    ],
    [
      'default-establishment com id numérico',
      { type: 'default-establishment', establishmentId: 9 },
    ],
  ])('ignora evento incompleto: %s', (_label, extra) => {
    const { events } = setup();
    emit({ id: 'bad', senderId: 'other-tab', ...extra });
    expect(events).toEqual([]);
  });

  it('ignora um evento repetido com o mesmo id', () => {
    const { events } = setup();
    const event = { id: 'dup-1', senderId: 'other-tab', type: 'logout' };
    emit(event);
    emit(event);
    emit({ ...event });
    expect(events).toEqual([{ id: 'dup-1', senderId: 'other-tab', type: 'logout' }]);
  });

  it('ignora eventos emitidos pela própria instância', () => {
    const { sync, events } = setup();
    const senderId = (sync as unknown as { senderId: string }).senderId;
    emit({ id: 'own-1', senderId, type: 'lock' });
    emit({ id: 'own-2', senderId, type: 'login', userId: 'u1' });
    expect(events).toEqual([]);
  });

  it('despacha eventos válidos de todos os tipos', () => {
    const { events } = setup();
    emit({ id: 'e-lock', senderId: 'other-tab', type: 'lock' });
    emit({ id: 'e-logout', senderId: 'other-tab', type: 'logout' });
    emit({ id: 'e-login', senderId: 'other-tab', type: 'login', userId: 'u1' });
    emit({ id: 'e-reauth', senderId: 'other-tab', type: 'reauthenticated', userId: 'u2' });
    emit({ id: 'e-sign', senderId: 'other-tab', type: 'signing-mode', active: true });
    emit({
      id: 'e-def',
      senderId: 'other-tab',
      type: 'default-establishment',
      establishmentId: 'est-9',
    });
    emit({
      id: 'e-def-null',
      senderId: 'other-tab',
      type: 'default-establishment',
      establishmentId: null,
    });
    expect(events).toEqual([
      { id: 'e-lock', senderId: 'other-tab', type: 'lock' },
      { id: 'e-logout', senderId: 'other-tab', type: 'logout' },
      { id: 'e-login', senderId: 'other-tab', type: 'login', userId: 'u1' },
      { id: 'e-reauth', senderId: 'other-tab', type: 'reauthenticated', userId: 'u2' },
      { id: 'e-sign', senderId: 'other-tab', type: 'signing-mode', active: true },
      {
        id: 'e-def',
        senderId: 'other-tab',
        type: 'default-establishment',
        establishmentId: 'est-9',
      },
      {
        id: 'e-def-null',
        senderId: 'other-tab',
        type: 'default-establishment',
        establishmentId: null,
      },
    ]);
  });
});
