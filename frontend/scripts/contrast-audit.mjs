// WCAG AA guard for docs/UI-GUIDELINES.md §Contraste: recomputes the documented token pairs and
// enforces the 12px text floor over every stylesheet, including the legacy CSS outside app folders.
// Run with `npm run lint:contrast`. Colours come only from src/tokens.css, so a token edit that
// breaks AA fails here instead of reaching the screen.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

const src = new URL('../src/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');

const tokens = readFileSync(join(src, 'tokens.css'), 'utf8');
const colors = Object.fromEntries(
  [...tokens.matchAll(/--color-([a-z0-9-]+):\s*(#[0-9a-fA-F]{3,8})\s*;/g)].map((m) => [m[1], m[2]]),
);

const channel = (value) => {
  const c = value / 255;
  return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
};
const luminance = (hex) => {
  const value = hex.replace('#', '');
  const full =
    value.length === 3
      ? value
          .split('')
          .map((c) => c + c)
          .join('')
      : value;
  const [r, g, b] = [0, 2, 4].map((i) => Number.parseInt(full.slice(i, i + 2), 16));
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
};
const ratio = (a, b) => {
  const [high, low] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (high + 0.05) / (low + 0.05);
};

/** [description, foreground, background, minimum] — 4.5 text, 3.0 large text and UI boundaries. */
const pairs = [
  ['texto principal sobre superfície', 'ink', 'surface', 4.5],
  ['texto principal sobre canvas', 'ink', 'canvas', 4.5],
  ['texto secundário sobre superfície', 'muted', 'surface', 4.5],
  ['texto secundário sobre canvas', 'muted', 'canvas', 4.5],
  ['texto secundário sobre fundo subtil', 'muted', 'subtle', 4.5],
  ['ligação sobre superfície', 'brand-700', 'surface', 4.5],
  ['texto do botão primário', 'surface', 'brand-700', 4.5],
  ['texto branco do botão primário', '#ffffff', 'brand-700', 4.5],
  ['texto branco do botão primário (hover)', '#ffffff', 'brand-800', 4.5],
  ['texto de perigo sobre superfície', 'danger', 'surface', 4.5],
  ['aviso de sucesso', 'success', 'success-soft', 4.5],
  ['aviso de aviso', 'warning', 'warning-soft', 4.5],
  ['aviso de perigo', 'danger', 'danger-soft', 4.5],
  ['aviso de informação', 'info', 'info-soft', 4.5],
  ['contorno de controlo sobre superfície', 'line-strong', 'surface', 3],
  ['contorno de controlo sobre canvas', 'line-strong', 'canvas', 3],
  ['anel de foco sobre superfície', 'brand-700', 'surface', 3],
  ['anel de foco sobre canvas', 'brand-700', 'canvas', 3],
  ['anel de foco sobre fundo subtil', 'brand-700', 'subtle', 3],
  ['etiquetas de estado (Confirmada)', 'brand-700', 'brand-50', 4.5],
  ['avatar', 'brand-700', 'brand-100', 4.5],
];

let failures = 0;
console.log('Contraste dos tokens (WCAG 2.2 AA):');
// A literal hex stands for itself; anything else is a token name.
const color = (name) => (name.startsWith('#') ? name : colors[name]);
for (const [label, fg, bg, min] of pairs) {
  const value = ratio(color(fg), color(bg));
  const ok = value + 0.005 >= min;
  if (!ok) failures++;
  console.log(
    `  ${ok ? 'ok ' : 'FALHA'} ${value.toFixed(2)}:1 (mínimo ${min}:1) — ${label} [${fg} sobre ${bg}]`,
  );
}

/** Every stylesheet in src/, legacy CSS included: text below 12px is never acceptable. */
// Print-only exceptions: a thermal receipt must fit 80mm paper, so its type stays at 10–11px.
// Anything rendered on screen has no exemption.
const printOnly = new Set(['app/domain/thermal-ticket.ts']);
const walk = (dir) =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (name === 'node_modules') return [];
    return statSync(path).isDirectory() ? walk(path) : [path];
  });
const small = [];
let exempt = 0;
for (const file of walk(src)) {
  if (!/\.(css|ts)$/.test(file) || file.endsWith('.spec.ts')) continue;
  const where = relative(src, file).replaceAll('\\', '/');
  const text = readFileSync(file, 'utf8');
  for (const match of text.matchAll(/font-size:\s*([0-9.]+)px/g)) {
    if (Number(match[1]) >= 12) continue;
    if (printOnly.has(where)) exempt++;
    else small.push(`${where}: ${match[1]}px`);
  }
}
console.log('\nTexto abaixo de 12px (docs/UI-GUIDELINES.md §Tipografia):');
if (small.length) {
  failures += small.length;
  for (const where of small) console.log(`  FALHA ${where}`);
} else {
  console.log(`  ok  nenhuma ocorrência (${exempt} de impressão térmica isentos)`);
}

if (failures) {
  console.error(`\n${failures} problema(s) de contraste ou tamanho de texto.`);
  process.exit(1);
}
console.log('\nContraste e tamanhos de texto conformes.');
