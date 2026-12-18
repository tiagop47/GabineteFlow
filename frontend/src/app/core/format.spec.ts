import { describe, expect, it } from 'vitest';
import { countLabel, euros } from './format';

describe('Formatação de valores para pessoas', () => {
  it('escreve dinheiro em euros com vírgula decimal', () => {
    // Intl separates the symbol with a no-break space.
    expect(euros(30)).toBe('30,00\u00a0€');
    expect(euros(12.5)).toBe('12,50\u00a0€');
  });

  it('concorda a palavra com a quantidade', () => {
    expect(countLabel(1, 'sessão', 'sessões')).toBe('1 sessão');
    expect(countLabel(0, 'sessão', 'sessões')).toBe('0 sessões');
    expect(countLabel(3, 'venda', 'vendas')).toBe('3 vendas');
  });
});
