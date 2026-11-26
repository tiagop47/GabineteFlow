import { TestBed } from '@angular/core/testing';
import { WhatsappContact } from './whatsapp-contact';

describe('Atalho manual WhatsApp', () => {
  it('abre apenas o contacto internacional, sem mensagem nem dados da marcação', () => {
    const fixture = TestBed.createComponent(WhatsappContact);
    fixture.componentRef.setInput('phone', '+351 (912) 345-678');
    fixture.detectChanges();
    const link: HTMLAnchorElement = fixture.nativeElement.querySelector('a');
    expect(link.href).toBe('https://wa.me/351912345678');
    expect(link.target).toBe('_blank');
    expect(link.rel).toContain('noopener');
  });

  it('mantém o botão visível e desativado se faltar o telefone ou o indicativo', () => {
    const fixture = TestBed.createComponent(WhatsappContact);
    for (const phone of [undefined, '', '912345678']) {
      fixture.componentRef.setInput('phone', phone);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('a')).toBeNull();
      expect(fixture.nativeElement.querySelector('button').disabled).toBe(true);
      expect(fixture.nativeElement.textContent).toContain('indicativo internacional');
    }
    fixture.componentRef.setInput('phone', '+351912345678');
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('a')).not.toBeNull();
  });
});
