import { encodeQrMatrix, renderQrSvg } from './qr-svg';

function countDark(matrix: boolean[][]): number {
  return matrix.flat().filter(Boolean).length;
}

// Decode from the public symbol so placement, masking and interleaving are covered.
function readCodewords(matrix: boolean[][], alignmentCenters: number[]): number[] {
  const size = matrix.length;
  const format = Array.from({ length: 15 }, (_, bit) => {
    const row = bit < 6 ? bit : bit < 8 ? bit + 1 : size - 15 + bit;
    return Number(matrix[row][8]) << bit;
  }).reduce((value, bit) => value | bit, 0);
  const mask = ((format ^ 0x5412) >>> 10) & 7;
  const reserved = Array.from({ length: size }, () => new Array<boolean>(size).fill(false));
  function reserve(row: number, col: number, height: number, width: number): void {
    for (let r = row; r < row + height; r++) reserved[r].fill(true, col, col + width);
  }

  reserve(0, 0, 9, 9);
  reserve(0, size - 8, 9, 8);
  reserve(size - 8, 0, 8, 9);
  for (const r of alignmentCenters) {
    for (const c of alignmentCenters) {
      if (!reserved[r][c]) reserve(r - 2, c - 2, 5, 5);
    }
  }
  reserve(6, 0, 1, size);
  reserve(0, 6, size, 1);
  if (size >= 45) {
    reserve(0, size - 11, 6, 3);
    reserve(size - 11, 0, 3, 6);
  }

  const codewords: number[] = [];
  let word = 0;
  let bitCount = 0;
  let upward = true;
  for (let right = size - 1; right > 0; right -= 2) {
    if (right === 6) right--;
    for (let step = 0; step < size; step++) {
      const r = upward ? size - 1 - step : step;
      for (const c of [right, right - 1]) {
        if (reserved[r][c]) continue;
        const product = r * c;
        const maskRemainders = [
          (r + c) % 2,
          r % 2,
          c % 3,
          (r + c) % 3,
          ((r >> 1) + Math.floor(c / 3)) % 2,
          (product % 2) + (product % 3),
          ((product % 2) + (product % 3)) % 2,
          ((product % 3) + ((r + c) % 2)) % 2,
        ];
        word = (word << 1) | Number(matrix[r][c] !== (maskRemainders[mask] === 0));
        if (++bitCount === 8) {
          codewords.push(word);
          word = 0;
          bitCount = 0;
        }
      }
    }
    upward = !upward;
  }
  return codewords;
}

function gfMultiply(a: number, b: number): number {
  let product = 0;
  while (b > 0) {
    if (b & 1) product ^= a;
    a <<= 1;
    if (a & 0x100) a ^= 0x11d;
    b >>= 1;
  }
  return product;
}

const blockLayouts = [
  { data: [16], parity: 10, centers: [] },
  { data: [28], parity: 16, centers: [6, 18] },
  { data: [44], parity: 26, centers: [6, 22] },
  { data: [32, 32], parity: 18, centers: [6, 26] },
  { data: [43, 43], parity: 24, centers: [6, 30] },
  { data: [27, 27, 27, 27], parity: 16, centers: [6, 34] },
  { data: [31, 31, 31, 31], parity: 18, centers: [6, 22, 38] },
  { data: [38, 38, 39, 39], parity: 22, centers: [6, 24, 42] },
  { data: [36, 36, 36, 37, 37], parity: 22, centers: [6, 26, 46] },
  { data: [43, 43, 43, 43, 44], parity: 26, centers: [6, 28, 50] },
];

function verifyBlocks(text: string, version: number): number[] {
  const matrix = encodeQrMatrix(text);
  expect(matrix).toHaveLength(17 + version * 4);
  const { data, parity, centers } = blockLayouts[version - 1];
  const words = readCodewords(matrix, centers);
  const blocks = data.map(() => [] as number[]);
  let offset = 0;
  for (let i = 0; i < Math.max(...data); i++) {
    blocks.forEach((block, index) => {
      if (i < data[index]) block.push(words[offset++]);
    });
  }
  const payload = blocks.flat();
  for (let i = 0; i < parity; i++) {
    blocks.forEach((block) => block.push(words[offset++]));
  }
  expect(offset).toBe(words.length);

  blocks.forEach((block, index) => {
    let root = 1;
    for (let i = 0; i < parity; i++) {
      const syndrome = block.reduce((value, word) => gfMultiply(value, root) ^ word, 0);
      expect(syndrome, `bloco ${index + 1}, síndrome ${i}`).toBe(0);
      root = gfMultiply(root, 2);
    }
  });
  return payload;
}

function bitString(bytes: readonly number[]): string {
  return bytes.map((byte) => byte.toString(2).padStart(8, '0')).join('');
}

describe('encodeQrMatrix', () => {
  it.each([14, 26, 42, 62, 84, 106, 122, 152, 180, 213].map((length, i) => [i + 1, length]))(
    'tem síndromes nulas em todos os blocos da versão %i',
    (version, length) => {
      const prefix = 'https://qr.pt/';
      const url = prefix.padEnd(length, 'a');
      const bytes = [...new TextEncoder().encode(url)];
      const count = length.toString(2).padStart(version < 10 ? 8 : 16, '0');
      expect(bitString(verifyBlocks(url, version))).toMatch(
        new RegExp(`^0100${count}${bitString(bytes)}`),
      );
    },
  );

  it('tem síndromes nulas na URL indicada na revisão', () => {
    verifyBlocks('https://clinica.exemplo.pt/marcar/431', 3);
  });

  it('preserva a primeira palavra de paridade a zero', () => {
    verifyBlocks('https://clinica.exemplo.pt/marcar/97', 3);
  });

  it('reserva 12 bits para ECI 26 e preserva os bytes UTF-8', () => {
    const url = 'https://a.b/ç'; // 14 bytes would fit version 1 without ECI.
    const bytes = [...new TextEncoder().encode(url)];
    expect(bytes).toHaveLength(14);
    expect(bitString(verifyBlocks(url, 2))).toMatch(
      new RegExp(`^011100011010010000001110${bitString(bytes)}`),
    );
  });

  it('gera matrizes nas dimensões das versões 1, 2, 3, 4 e 7', () => {
    const cases: Array<[number, number]> = [
      [14, 21], // versão 1
      [26, 25], // versão 2
      [42, 29], // versão 3
      [62, 33], // versão 4
      [122, 45], // versão 7
    ];
    for (const [length, expectedSize] of cases) {
      const matrix = encodeQrMatrix('a'.repeat(length));
      expect(matrix.length).toBe(expectedSize);
      for (const row of matrix) expect(row.length).toBe(expectedSize);
    }
  });

  it('é determinístico para o mesmo conteúdo', () => {
    const text = 'https://clinica.exemplo.pt/marcar/clinica-central';
    expect(encodeQrMatrix(text)).toEqual(encodeQrMatrix(text));
  });

  it('codifica UTF-8 multi-byte dentro da capacidade', () => {
    const matrix = encodeQrMatrix('ç'.repeat(100)); // 200 bytes UTF-8 -> versão 10
    expect(matrix.length).toBe(57);
    expect(countDark(matrix)).toBeGreaterThan(0);
  });

  it('rejeita texto vazio', () => {
    expect(() => encodeQrMatrix('')).toThrow(/empty/i);
  });

  it('rejeita conteúdo acima da capacidade da versão 10', () => {
    expect(() => encodeQrMatrix('a'.repeat(300))).toThrow(/too long/i);
    expect(() => encodeQrMatrix('ç'.repeat(200))).toThrow(/too long/i); // 400 bytes
  });

  it('desenha os padrões de posição nos três cantos', () => {
    const matrix = encodeQrMatrix('teste');
    const size = matrix.length;
    const finder = (row: number, col: number) => {
      // Recoloca o canto para (0,0) e verifica o 7x7 do finder.
      for (let r = 0; r < 7; r++) {
        for (let c = 0; c < 7; c++) {
          const expected =
            r === 0 || r === 6 || c === 0 || c === 6 || (r >= 2 && r <= 4 && c >= 2 && c <= 4);
          expect(matrix[row + r][col + c]).toBe(expected);
        }
      }
    };
    finder(0, 0);
    finder(0, size - 7);
    finder(size - 7, 0);
  });

  it('desenha o padrão de sincronização a alternar na linha e coluna 6', () => {
    const matrix = encodeQrMatrix('teste');
    const size = matrix.length;
    for (let i = 8; i < size - 8; i++) {
      expect(matrix[6][i]).toBe(i % 2 === 0);
      expect(matrix[i][6]).toBe(i % 2 === 0);
    }
  });

  it('inclui padrão de alinhamento na versão 2 ou superior', () => {
    const matrix = encodeQrMatrix('a'.repeat(26)); // versão 2 -> centros [6, 18]
    expect(matrix[18][18]).toBe(true); // centro escuro
    expect(matrix[17][18]).toBe(false); // anel claro
    expect(matrix[16][16]).toBe(true); // canto do quadrado escuro
  });
});

describe('renderQrSvg', () => {
  const url = 'https://clinica.exemplo.pt/marcar/clinica-central/conta';

  it('produz SVG válido com zona de silêncio, fundo branco e um único path', () => {
    const svg = renderQrSvg(url);
    expect(svg).toContain('<svg xmlns="http://www.w3.org/2000/svg"');
    expect(svg).toContain('viewBox="0 0 41 41"'); // versão 4 (57 bytes) + margem 4
    expect(svg).toContain('fill="white"');
    expect(svg).toContain('fill="black"');
    expect(svg).not.toContain('#');
    expect(svg.match(/<path/g)).toHaveLength(1);

    const doc = new DOMParser().parseFromString(svg, 'image/svg+xml');
    expect(doc.querySelector('parsererror')).toBeNull();
    expect(doc.documentElement.tagName).toBe('svg');
    expect(doc.querySelectorAll('path')).toHaveLength(1);
    expect(doc.querySelector('rect')).not.toBeNull();
  });

  it('respeita margem e tamanho pedidos', () => {
    const svg = renderQrSvg('a'.repeat(14), { margin: 2, size: 100 });
    expect(svg).toContain('viewBox="0 0 25 25"'); // 21 + 2*2
    expect(svg).toContain('width="100" height="100"');
    // Primeira coordenada do path nunca entra na zona de silêncio (margem 2).
    const d = svg.match(/<path d="([^"]+)"/)![1];
    const first = d.match(/M(\d+) (\d+)/)!;
    expect(Number(first[1])).toBeGreaterThanOrEqual(2);
    expect(Number(first[2])).toBeGreaterThanOrEqual(2);
  });

  it('inclui título acessível quando label é fornecido', () => {
    const svg = renderQrSvg('abc', { label: 'Ligação "aspas" & símbolos' });
    expect(svg).toContain('role="img"');
    expect(svg).toContain('&quot;aspas&quot; &amp; símbolos');
  });

  it('codifica a URL de marcação real sem erros', () => {
    const svg = renderQrSvg(url);
    expect(svg).toContain('</svg>');
    expect(renderQrSvg(url)).toBe(svg);
  });
});
