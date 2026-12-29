import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Session } from './auth';
import { injectClinicOperation } from './clinic-operation';

@Component({ template: '' })
class OperationHost {
  readonly operation = injectClinicOperation();
}

describe('ClinicOperation', () => {
  function setup() {
    const fixture = TestBed.createComponent(OperationHost);
    return {
      fixture,
      operation: fixture.componentInstance.operation,
      session: TestBed.inject(Session),
    };
  }

  it('mantém o ticket atual e dono do busy enquanto a operação está em curso', () => {
    const { operation } = setup();
    const ticket = operation.begin();
    expect(ticket.current()).toBe(true);
    expect(ticket.ownsBusy()).toBe(true);
  });

  it('perde current() mas mantém ownsBusy() quando o contexto do gabinete muda', () => {
    const { operation, session } = setup();
    const ticket = operation.begin();
    session.bumpContextEpoch();
    session.bumpContextEpoch();
    expect(ticket.current()).toBe(false);
    expect(ticket.ownsBusy()).toBe(true);
  });

  it('invalida o ticket anterior quando uma nova operação começa', () => {
    const { operation } = setup();
    const first = operation.begin();
    const second = operation.begin();
    expect(first.current()).toBe(false);
    expect(first.ownsBusy()).toBe(false);
    expect(second.current()).toBe(true);
    expect(second.ownsBusy()).toBe(true);
  });

  it('invalidate() liberta o ticket em curso sem novo begin', () => {
    const { operation } = setup();
    const ticket = operation.begin();
    operation.invalidate();
    expect(ticket.current()).toBe(false);
    expect(ticket.ownsBusy()).toBe(false);
  });

  it('current() e ownsBusy() ficam falsos depois de destruir o contexto', () => {
    const { fixture, operation } = setup();
    const ticket = operation.begin();
    fixture.destroy();
    expect(ticket.current()).toBe(false);
    expect(ticket.ownsBusy()).toBe(false);
  });
});
