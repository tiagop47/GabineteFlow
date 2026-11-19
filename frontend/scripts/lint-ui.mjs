// Guard for docs/UI-GUIDELINES.md §3/§9: UI code must not bypass the design tokens.
// Existing debt is baselined; new violations fail. `--strict` rejects all remaining debt.
import { readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { join, relative } from 'node:path';

const root = new URL('../src/app/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');
// Every UI folder: features plus the shell (layout/) and the shared primitives (shared/).
const scanned = ['features', 'layout', 'shared'];
const rules = [
  { name: 'cor hexadecimal', pattern: /#[0-9a-fA-F]{3,8}\b/g, files: /\.(css|html|ts)$/ },
  { name: 'font-size em px', pattern: /font-size:\s*\d+(\.\d+)?px/g, files: /\.css$/ },
  { name: 'font-family', pattern: /font-family\s*:/g, files: /\.css$/ },
  { name: 'valor arbitrário Tailwind', pattern: /\b[a-z-]+-\[[^\]]+\]/g, files: /\.(html|ts)$/ },
];
const walk = (dir) =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? walk(path) : [path];
  });
const findings = new Map();
for (const file of scanned.flatMap((dir) => walk(join(root, dir)))) {
  if (file.endsWith('.spec.ts')) continue;
  const text = readFileSync(file, 'utf8');
  for (const rule of rules) {
    if (!rule.files.test(file)) continue;
    const count = text.match(rule.pattern)?.length ?? 0;
    if (count) findings.set(`${relative(root, file).replaceAll('\\', '/')}: ${rule.name}`, count);
  }
}
const total = [...findings.values()].reduce((a, b) => a + b, 0);
for (const [where, count] of [...findings].sort((a, b) => b[1] - a[1]))
  console.log(`${String(count).padStart(4)}  ${where}`);
console.log(`\n${total} ocorrência(s) fora dos tokens em ${findings.size} ponto(s).`);
// Existing debt may shrink. New files and increases in an existing rule fail immediately.
const baselinePath = new URL('./ui-lint-baseline.json', import.meta.url);
if (process.argv.includes('--write-baseline')) {
  writeFileSync(baselinePath, JSON.stringify(Object.fromEntries(findings), null, 2) + '\n');
} else {
  const baseline = JSON.parse(readFileSync(baselinePath, 'utf8'));
  const regressions = [...findings].filter(([where, count]) => count > (baseline[where] ?? 0));
  if (regressions.length) {
    console.error('Novas violações de UI: use os tokens e componentes partilhados.');
    for (const [where, count] of regressions)
      console.error(`  ${where}: ${baseline[where] ?? 0} → ${count}`);
    process.exitCode = 1;
  }
}

// Global stylesheets in src/ (tokens.css defines the palette and is the only file exempt). Every
// colour must be a token; the hex values that remain are listed here, with their reason and count.
// More occurrences than allowed fail; fewer fail under --strict so the list never hides new ones.
const globalAllowed = {
  'styles.css': {
    // @media print: A4 reports and the 80mm thermal ticket print black on white, whatever the tokens.
    '#ffffff': 1,
    '#000000': 1,
    '#fff': 2,
    '#000': 1,
  },
  // WhatsApp's own green identifies the contact action (label in ink, 6.06:1; see lint:contrast).
  'styles-components.css': { '#25d366': 1 },
};
const globalDir = new URL('../src/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');
let globalFailures = 0;
for (const name of readdirSync(globalDir).filter((n) => n.endsWith('.css') && n !== 'tokens.css')) {
  const css = readFileSync(join(globalDir, name), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
  const counts = {};
  for (const [hex] of css.matchAll(/#[0-9a-fA-F]{3,8}\b/g))
    counts[hex.toLowerCase()] = (counts[hex.toLowerCase()] ?? 0) + 1;
  const allowed = globalAllowed[name] ?? {};
  for (const hex of new Set([...Object.keys(counts), ...Object.keys(allowed)])) {
    const [found, limit] = [counts[hex] ?? 0, allowed[hex] ?? 0];
    if (found > limit) {
      console.error(
        `src/${name}: ${hex} ${found}× (permitido ${limit}) — use um token de tokens.css.`,
      );
      globalFailures++;
    } else if (found < limit && process.argv.includes('--strict')) {
      console.error(
        `src/${name}: ${hex} ${found}× (lista permite ${limit}) — reduza a lista em lint-ui.mjs.`,
      );
      globalFailures++;
    }
  }
}
console.log(
  `CSS global: ${globalFailures ? `${globalFailures} cor(es) fora dos tokens` : 'só tokens e exceções listadas'}.`,
);
if (globalFailures) process.exitCode = 1;
if (process.argv.includes('--strict') && total > 0) process.exit(1);
