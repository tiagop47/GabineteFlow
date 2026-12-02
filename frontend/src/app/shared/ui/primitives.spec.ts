import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { UI_PRIMITIVES } from './primitives';

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [...UI_PRIMITIVES],
  template: `
    <form (submit)="$event.preventDefault()">
      <label for="field">Nome</label><input gfField id="field" required />
      <button gfButton type="submit" disabled>Guardar</button>
    </form>
    <gf-alert tone="danger">Não foi possível guardar</gf-alert>
    <gf-alert tone="success">Guardado</gf-alert>
    <section gfCard>
      <gf-empty-state title="Sem registos" description="Escolha outra data." />
    </section>
    <gf-badge tone="success">Ativa</gf-badge>
    <p class="sr-only" role="status">A carregar.</p>
    <gf-skeleton width="half" />
    <table gfTable>
      <caption>
        Equipa
      </caption>
      <thead>
        <tr>
          <th scope="col">Nome</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>Ana</td>
        </tr>
      </tbody>
    </table>
  `,
})
class Example {}

describe('Primitivas partilhadas', () => {
  it('preserva validação, associação de label e disabled dos controlos nativos', () => {
    const fixture = TestBed.createComponent(Example);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const field = html.querySelector('input')!;
    expect(field.labels?.[0].textContent).toBe('Nome');
    expect(field.checkValidity()).toBe(false);
    expect(html.querySelector('button')!.disabled).toBe(true);
    expect(html.querySelector('button')!.type).toBe('submit');
  });
  it('anuncia erros e confirmações com papéis distintos e conserva semântica da tabela', () => {
    const fixture = TestBed.createComponent(Example);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    expect(html.querySelector('[role=alert]')!.textContent).toContain('Não foi possível guardar');
    expect(html.querySelector('[role=status]')!.textContent).toBe('Guardado');
    expect(html.querySelector('caption')!.textContent?.trim()).toBe('Equipa');
    expect(html.querySelector('th')!.scope).toBe('col');
    expect(html.textContent).toContain('Sem registos');
  });
  it('usa os raios do contrato: botões pílula (rounded-full), campos e alertas rounded-md, cartões rounded-xl', () => {
    const fixture = TestBed.createComponent(Example);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const classes = (selector: string) => html.querySelector(selector)!.className.split(/\s+/);
    expect(classes('input')).toContain('rounded-md');
    expect(classes('input')).not.toContain('rounded-xl');
    expect(classes('[role=alert]')).toContain('rounded-md');
    expect(classes('[role=alert]')).not.toContain('rounded-xl');
    expect(classes('button')).toContain('rounded-full');
    expect(classes('[gfCard]')).toContain('rounded-xl');
    expect(classes('[gfCard]')).not.toContain('rounded-md');
  });
  it('distingue cursor de botão desativado e botão ocupado', () => {
    const fixture = TestBed.createComponent(Example);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const classes = html.querySelector('button')!.className.split(/\s+/);
    expect(classes).toContain('disabled:cursor-not-allowed');
    expect(classes).toContain('aria-busy:cursor-wait!');
  });
  it('mostra o mesmo anel de foco em campos e botões', () => {
    const fixture = TestBed.createComponent(Example);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    for (const selector of ['input', 'button']) {
      const classes = html.querySelector(selector)!.classList;
      for (const ring of [
        'focus-visible:outline-2',
        'focus-visible:outline-offset-2',
        'focus-visible:outline-brand-700',
      ])
        expect(classes.contains(ring)).toBe(true);
    }
  });
  it('esconde o esqueleto de carregamento de quem usa leitor de ecrã', () => {
    const fixture = TestBed.createComponent(Example);
    fixture.detectChanges();
    const html = fixture.nativeElement as HTMLElement;
    const skeleton = html.querySelector('gf-skeleton')!;
    expect(skeleton.getAttribute('aria-hidden')).toBe('true');
    expect(skeleton.querySelector('span')!.className).toContain('animate-pulse');
    expect(html.querySelector('p[role=status]')!.textContent).toBe('A carregar.');
  });
});
