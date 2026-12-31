/**
 * Deterministic ISO/IEC 18004 QR Code encoder (byte mode, UTF-8, ECC level M,
 * versions 1-10). Pure TypeScript, no dependencies.
 */

const MAX_VERSION = 10;
const MODE_8BIT_BYTE = 0x4;
const MODE_ECI = 0x7;
const ECI_UTF8 = 26;
// QRErrorCorrectionLevel.M mapped to format bits 00 (per ISO/IEC 18004 table).
const ECC_M_FORMAT = 0;

// Reed-Solomon block layout for ECC level M, versions 1-10.
// Each triple is [blockCount, totalCodewords, dataCodewords]; consecutive
// triples describe groups of blocks with different data lengths.
const RS_BLOCK_TABLE_M: readonly (readonly number[])[] = [
  [1, 26, 16], // v1
  [1, 44, 28], // v2
  [1, 70, 44], // v3
  [2, 50, 32], // v4
  [2, 67, 43], // v5
  [4, 43, 27], // v6
  [4, 49, 31], // v7
  [2, 60, 38, 2, 61, 39], // v8
  [3, 58, 36, 2, 59, 37], // v9
  [4, 69, 43, 1, 70, 44], // v10
];

// Alignment pattern centre coordinates, index = version - 1.
const ALIGNMENT_POSITIONS: readonly (readonly number[])[] = [
  [],
  [6, 18],
  [6, 22],
  [6, 26],
  [6, 30],
  [6, 34],
  [6, 22, 38],
  [6, 24, 42],
  [6, 26, 46],
  [6, 28, 50],
];

const PAD0 = 0xec;
const PAD1 = 0x11;

// Galois field GF(256) tables, primitive polynomial x^8+x^4+x^3+x^2+1 (0x11d).
const EXP_TABLE = new Array<number>(256);
const LOG_TABLE = new Array<number>(256);
for (let i = 0; i < 8; i++) EXP_TABLE[i] = 1 << i;
for (let i = 8; i < 256; i++) {
  EXP_TABLE[i] = EXP_TABLE[i - 4] ^ EXP_TABLE[i - 5] ^ EXP_TABLE[i - 6] ^ EXP_TABLE[i - 8];
}
for (let i = 0; i < 255; i++) LOG_TABLE[EXP_TABLE[i]] = i;

function gexp(n: number): number {
  let e = n;
  while (e < 0) e += 255;
  while (e >= 256) e -= 255;
  return EXP_TABLE[e];
}

function glog(n: number): number {
  if (n < 1) throw new Error(`glog(${n})`);
  return LOG_TABLE[n];
}

function getBchDigit(data: number): number {
  let digit = 0;
  let d = data;
  while (d !== 0) {
    digit++;
    d = Math.floor(d / 2);
  }
  return digit;
}

const G15 = (1 << 10) | (1 << 8) | (1 << 5) | (1 << 4) | (1 << 2) | (1 << 1) | (1 << 0);
const G18 =
  (1 << 12) | (1 << 11) | (1 << 10) | (1 << 9) | (1 << 8) | (1 << 5) | (1 << 2) | (1 << 0);
const G15_MASK = (1 << 14) | (1 << 12) | (1 << 10) | (1 << 4) | (1 << 1);

function bchTypeInfo(data: number): number {
  let d = data << 10;
  while (getBchDigit(d) - getBchDigit(G15) >= 0) {
    d ^= G15 << (getBchDigit(d) - getBchDigit(G15));
  }
  return ((data << 10) | d) ^ G15_MASK;
}

function bchTypeNumber(data: number): number {
  let d = data << 12;
  while (getBchDigit(d) - getBchDigit(G18) >= 0) {
    d ^= G18 << (getBchDigit(d) - getBchDigit(G18));
  }
  return (data << 12) | d;
}

interface RsBlock {
  readonly totalCount: number;
  readonly dataCount: number;
}

function getRsBlocks(version: number): RsBlock[] {
  const table = RS_BLOCK_TABLE_M[version - 1];
  const blocks: RsBlock[] = [];
  for (let i = 0; i < table.length; i += 3) {
    const count = table[i];
    const totalCount = table[i + 1];
    const dataCount = table[i + 2];
    for (let j = 0; j < count; j++) blocks.push({ totalCount, dataCount });
  }
  return blocks;
}

function totalDataCount(version: number): number {
  return getRsBlocks(version).reduce((sum, b) => sum + b.dataCount, 0);
}

// Polynomial coefficients, highest degree first.
type Poly = number[];

function polyMultiply(a: Poly, b: Poly): Poly {
  const result = new Array<number>(a.length + b.length - 1).fill(0);
  for (let i = 0; i < a.length; i++) {
    for (let j = 0; j < b.length; j++) {
      result[i + j] ^= gexp(glog(a[i]) + glog(b[j]));
    }
  }
  // Strip leading zeros (highest degree first).
  let offset = 0;
  while (offset < result.length && result[offset] === 0) offset++;
  return result.slice(offset);
}

function stripLeadingZeros(poly: Poly): Poly {
  let offset = 0;
  while (offset < poly.length && poly[offset] === 0) offset++;
  return poly.slice(offset);
}

function polyMod(a: Poly, b: Poly): Poly {
  let rem = stripLeadingZeros(a);
  while (rem.length >= b.length && rem.length > 0) {
    const ratio = glog(rem[0]) - glog(b[0]);
    const next = rem.slice();
    for (let i = 0; i < b.length; i++) {
      next[i] ^= gexp(glog(b[i]) + ratio);
    }
    rem = stripLeadingZeros(next);
  }
  return rem;
}

function errorCorrectPolynomial(degree: number): Poly {
  let poly: Poly = [1];
  for (let i = 0; i < degree; i++) {
    poly = polyMultiply(poly, [1, gexp(i)]);
  }
  return poly;
}

class BitBuffer {
  private readonly bytes: number[] = [];
  private length = 0;

  put(num: number, bitLength: number): void {
    for (let i = 0; i < bitLength; i++) {
      this.putBit(((num >>> (bitLength - i - 1)) & 1) === 1);
    }
  }

  putBit(bit: boolean): void {
    const index = Math.floor(this.length / 8);
    if (this.bytes.length <= index) this.bytes.push(0);
    if (bit) this.bytes[index] |= 0x80 >>> (this.length % 8);
    this.length++;
  }

  putByte(byte: number): void {
    this.put(byte, 8);
  }

  getLengthInBits(): number {
    return this.length;
  }

  getBytes(): readonly number[] {
    return this.bytes;
  }
}

function charCountBits(version: number): number {
  return version < 10 ? 8 : 16;
}

function encodePayloadBytes(
  version: number,
  data: Uint8Array,
  needsEci: boolean,
): readonly number[] {
  const buffer = new BitBuffer();
  if (needsEci) {
    buffer.put(MODE_ECI, 4);
    buffer.put(ECI_UTF8, 8);
  }
  buffer.put(MODE_8BIT_BYTE, 4);
  buffer.put(data.length, charCountBits(version));
  for (const byte of data) buffer.put(byte, 8);

  const totalBits = totalDataCount(version) * 8;
  if (buffer.getLengthInBits() > totalBits) {
    throw new Error('QR payload exceeds version capacity');
  }
  if (buffer.getLengthInBits() + 4 <= totalBits) buffer.put(0, 4);
  while (buffer.getLengthInBits() % 8 !== 0) buffer.putBit(false);

  const raw = buffer.getBytes();
  while (buffer.getLengthInBits() < totalBits) {
    buffer.putByte(PAD0);
    if (buffer.getLengthInBits() >= totalBits) break;
    buffer.putByte(PAD1);
  }
  return raw;
}

function computeBlockErrorCorrection(dataCodewords: number[], ecCount: number): number[] {
  const rsPoly = errorCorrectPolynomial(ecCount);
  // Shift the data by the generator degree before computing the remainder.
  const rawPoly: Poly = [...dataCodewords, ...new Array<number>(rsPoly.length - 1).fill(0)];
  const remainder = polyMod(rawPoly, rsPoly);
  const ec = new Array<number>(ecCount).fill(0);
  const shift = ec.length - remainder.length;
  for (let i = 0; i < remainder.length; i++) {
    ec[shift + i] = remainder[i];
  }
  return ec;
}

function interleaveGroups(groups: number[][], maxLength: number): number[] {
  const output: number[] = [];
  for (let i = 0; i < maxLength; i++) {
    for (const group of groups) {
      if (i < group.length) output.push(group[i]);
    }
  }
  return output;
}

function buildDataCodewords(version: number, data: Uint8Array, needsEci: boolean): number[] {
  const blocks = getRsBlocks(version);
  const raw = encodePayloadBytes(version, data, needsEci);

  const dcData: number[][] = [];
  const ecData: number[][] = [];
  let offset = 0;
  let maxDc = 0;
  let maxEc = 0;
  for (const block of blocks) {
    const ecCount = block.totalCount - block.dataCount;
    maxDc = Math.max(maxDc, block.dataCount);
    maxEc = Math.max(maxEc, ecCount);
    const dataCodewords = raw.slice(offset, offset + block.dataCount);
    offset += block.dataCount;
    dcData.push([...dataCodewords]);
    ecData.push(computeBlockErrorCorrection(dataCodewords, ecCount));
  }

  return [...interleaveGroups(dcData, maxDc), ...interleaveGroups(ecData, maxEc)];
}

type MaskFunction = (row: number, col: number) => boolean;

function maskFunction(mask: number): MaskFunction {
  switch (mask) {
    case 0:
      return (i, j) => (i + j) % 2 === 0;
    case 1:
      return (i) => i % 2 === 0;
    case 2:
      return (i, j) => j % 3 === 0;
    case 3:
      return (i, j) => (i + j) % 3 === 0;
    case 4:
      return (i, j) => (Math.floor(i / 2) + Math.floor(j / 3)) % 2 === 0;
    case 5:
      return (i, j) => ((i * j) % 2) + ((i * j) % 3) === 0;
    case 6:
      return (i, j) => (((i * j) % 2) + ((i * j) % 3)) % 2 === 0;
    case 7:
      return (i, j) => (((i * j) % 3) + ((i + j) % 2)) % 2 === 0;
    default:
      throw new Error(`bad maskPattern:${mask}`);
  }
}

function setupFinderPattern(modules: (boolean | null)[][], row: number, col: number): void {
  const size = modules.length;
  for (let r = -1; r <= 7; r++) {
    const targetRow = row + r;
    if (targetRow < 0 || targetRow >= size) continue;
    for (let c = -1; c <= 7; c++) {
      const targetCol = col + c;
      if (targetCol < 0 || targetCol >= size) continue;
      const ring = Math.max(Math.abs(r - 3), Math.abs(c - 3));
      modules[targetRow][targetCol] = ring <= 1 || ring === 3;
    }
  }
}

function setupTimingPattern(modules: (boolean | null)[][]): void {
  const size = modules.length;
  for (let r = 8; r < size - 8; r++) {
    if (modules[r][6] !== null) continue;
    modules[r][6] = r % 2 === 0;
  }
  for (let c = 8; c < size - 8; c++) {
    if (modules[6][c] !== null) continue;
    modules[6][c] = c % 2 === 0;
  }
}

function setupAlignmentPatterns(modules: (boolean | null)[][], version: number): void {
  const positions = ALIGNMENT_POSITIONS[version - 1];
  for (const row of positions) {
    for (const col of positions) {
      if (modules[row][col] !== null) continue;
      for (let r = -2; r <= 2; r++) {
        for (let c = -2; c <= 2; c++) {
          const dark = r === -2 || r === 2 || c === -2 || c === 2 || (r === 0 && c === 0);
          modules[row + r][col + c] = dark;
        }
      }
    }
  }
}

function setupTypeNumber(modules: (boolean | null)[][], version: number): void {
  const size = modules.length;
  const bits = bchTypeNumber(version);
  for (let i = 0; i < 18; i++) {
    const mod = ((bits >> i) & 1) === 1;
    modules[Math.floor(i / 3)][(i % 3) + size - 8 - 3] = mod;
  }
  for (let i = 0; i < 18; i++) {
    const mod = ((bits >> i) & 1) === 1;
    modules[(i % 3) + size - 8 - 3][Math.floor(i / 3)] = mod;
  }
}

function setupTypeInfo(modules: (boolean | null)[][], mask: number): void {
  const size = modules.length;
  const bits = bchTypeInfo((ECC_M_FORMAT << 3) | mask);

  // Vertical copy.
  for (let i = 0; i < 15; i++) {
    const mod = ((bits >> i) & 1) === 1;
    if (i < 6) modules[i][8] = mod;
    else if (i < 8) modules[i + 1][8] = mod;
    else modules[size - 15 + i][8] = mod;
  }
  // Horizontal copy.
  for (let i = 0; i < 15; i++) {
    const mod = ((bits >> i) & 1) === 1;
    if (i < 8) modules[8][size - i - 1] = mod;
    else if (i < 9) modules[8][15 - i - 1 + 1] = mod;
    else modules[8][15 - i - 1] = mod;
  }
  // Always-dark module.
  modules[size - 8][8] = true;
}

function mapData(modules: (boolean | null)[][], data: readonly number[], mask: number): void {
  const size = modules.length;
  const maskFn = maskFunction(mask);
  let inc = -1;
  let row = size - 1;
  let bitIndex = 7;
  let byteIndex = 0;

  for (let col = size - 1; col > 0; col -= 2) {
    if (col === 6) col -= 1;
    for (;;) {
      for (let c = 0; c < 2; c++) {
        if (modules[row][col - c] === null) {
          let dark = false;
          if (byteIndex < data.length) {
            dark = ((data[byteIndex] >>> bitIndex) & 1) === 1;
          }
          if (maskFn(row, col - c)) dark = !dark;
          modules[row][col - c] = dark;
          bitIndex -= 1;
          if (bitIndex === -1) {
            byteIndex++;
            bitIndex = 7;
          }
        }
      }
      row += inc;
      if (row < 0 || size <= row) {
        row -= inc;
        inc = -inc;
        break;
      }
    }
  }
}

function buildModules(version: number, data: readonly number[], mask: number): boolean[][] {
  const size = version * 4 + 17;
  const modules: (boolean | null)[][] = Array.from({ length: size }, () =>
    new Array<boolean | null>(size).fill(null),
  );

  setupFinderPattern(modules, 0, 0);
  setupFinderPattern(modules, size - 7, 0);
  setupFinderPattern(modules, 0, size - 7);
  setupAlignmentPatterns(modules, version);
  setupTimingPattern(modules);
  setupTypeInfo(modules, mask);
  if (version >= 7) setupTypeNumber(modules, version);
  mapData(modules, data, mask);
  return modules.map((row) => row.map((module) => module === true));
}

function linePenalty(line: readonly boolean[]): number {
  let penalty = 0;
  let run = 1;
  for (let i = 1; i < line.length; i++) {
    run = line[i] === line[i - 1] ? run + 1 : 1;
    if (run === 5) penalty += 3;
    if (run > 5) penalty++;
  }

  const pattern = [true, false, true, true, true, false, true];
  for (let start = 0; start + pattern.length <= line.length; start++) {
    if (!pattern.every((dark, i) => line[start + i] === dark)) continue;
    const end = start + pattern.length;
    const lightBefore = start >= 4 && line.slice(start - 4, start).every((dark) => !dark);
    const lightAfter = end + 4 <= line.length && line.slice(end, end + 4).every((dark) => !dark);
    if (lightBefore || lightAfter) penalty += 40;
  }
  return penalty;
}

function maskPenalty(modules: boolean[][]): number {
  const size = modules.length;
  let penalty = 0;
  let darkCount = 0;
  for (let row = 0; row < size; row++) {
    penalty += linePenalty(modules[row]) + linePenalty(modules.map((line) => line[row]));
    for (let col = 0; col < size; col++) {
      const dark = modules[row][col];
      if (dark) darkCount++;
      if (
        row > 0 &&
        col > 0 &&
        dark === modules[row - 1][col] &&
        dark === modules[row][col - 1] &&
        dark === modules[row - 1][col - 1]
      ) {
        penalty += 3;
      }
    }
  }

  const darkPercent = (100 * darkCount) / (size * size);
  return penalty + Math.floor(Math.abs(darkPercent - 50) / 5) * 10;
}

/**
 * Encodes text as a QR matrix (byte mode, UTF-8, ECC level M).
 * Returns a size x size grid where `true` is a dark module.
 */
export function encodeQrMatrix(text: string): boolean[][] {
  if (!text) throw new Error('QR code text must not be empty');
  const bytes = new TextEncoder().encode(text);
  const needsEci = bytes.some((byte) => byte >= 0x80);

  let version = -1;
  for (let v = 1; v <= MAX_VERSION; v++) {
    const bits = (needsEci ? 12 : 0) + 4 + charCountBits(v) + bytes.length * 8;
    if (bits <= totalDataCount(v) * 8) {
      version = v;
      break;
    }
  }
  if (version < 0) {
    throw new Error(
      `QR payload too long: ${bytes.length} bytes exceed version ${MAX_VERSION} capacity`,
    );
  }

  const data = buildDataCodewords(version, bytes, needsEci);

  let matrix: boolean[][] = [];
  let bestPoint = Number.POSITIVE_INFINITY;
  for (let mask = 0; mask < 8; mask++) {
    const candidate = buildModules(version, data, mask);
    const point = maskPenalty(candidate);
    if (point < bestPoint) {
      bestPoint = point;
      matrix = candidate;
    }
  }

  return matrix;
}

function escapeXml(value: string): string {
  return value
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&apos;');
}

export interface RenderQrSvgOptions {
  /** Quiet zone width in modules (default 4). */
  readonly margin?: number;
  /** Rendered width/height in px; defaults to the SVG unit size. */
  readonly size?: number;
  /** Accessible title for the code. */
  readonly label?: string;
}

export interface QrSvgGeometry {
  /** Side length of the viewBox in modules (matrix size plus quiet zone). */
  readonly dimension: number;
  /** SVG path data covering every dark module. */
  readonly path: string;
}

/**
 * Returns the viewBox dimension and path data for the QR code of `text`,
 * without wrapping them in an SVG document. Lets callers build the markup
 * with framework bindings instead of injecting raw HTML.
 */
export function qrSvgGeometry(text: string, margin = 4): QrSvgGeometry {
  const matrix = encodeQrMatrix(text);
  const size = matrix.length;
  const dimension = size + margin * 2;

  const d: string[] = [];
  for (let row = 0; row < size; row++) {
    for (let col = 0; col < size; col++) {
      if (matrix[row][col]) {
        d.push(`M${col + margin} ${row + margin}h1v1h-1z`);
      }
    }
  }
  return { dimension, path: d.join('') };
}

/**
 * Renders the QR code as a standalone, crisp SVG string with a white
 * background and a single path for all dark modules.
 */
export function renderQrSvg(text: string, options: RenderQrSvgOptions = {}): string {
  const margin = options.margin ?? 4;
  const { dimension, path } = qrSvgGeometry(text, margin);

  const parts: string[] = [];
  parts.push(
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${dimension} ${dimension}"` +
      ` width="${options.size ?? dimension}" height="${options.size ?? dimension}"` +
      ` shape-rendering="crispEdges"`,
  );
  if (options.label) {
    parts.push(` role="img" aria-label="${escapeXml(options.label)}"`);
  }
  parts.push('>');
  parts.push(`<rect width="${dimension}" height="${dimension}" fill="white"/>`);
  parts.push(`<path d="${path}" fill="black"/>`);
  parts.push('</svg>');
  return parts.join('');
}
