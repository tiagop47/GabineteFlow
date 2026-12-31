// Compares two visual sweeps (e2e/visual-sweep.spec.ts): share of changed pixels and height change per capture.
// Usage: node scripts/compare-sweep.mjs antes depois
// Data differs between runs (names, dates), so small percentages are expected; large ones deserve a look.
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { createRequire } from 'node:module';

const { PNG } = createRequire(import.meta.url)('playwright-core/lib/utilsBundle');
const [before = 'antes', after = 'depois'] = process.argv.slice(2);
const root = process.env['GF_SWEEP_DIR'] || '../.local/sweep';
const read = (dir, file) => PNG.sync.read(readFileSync(join(root, dir, file)));

const rows = [];
for (const file of readdirSync(join(root, before)).filter((f) => f.endsWith('.png'))) {
  let a, b;
  try {
    [a, b] = [read(before, file), read(after, file)];
  } catch {
    rows.push({ file, changed: 'em falta', height: '' });
    continue;
  }
  const width = Math.min(a.width, b.width),
    height = Math.min(a.height, b.height);
  let changed = 0;
  for (let y = 0; y < height; y++)
    for (let x = 0; x < width; x++) {
      const i = (y * a.width + x) * 4,
        j = (y * b.width + x) * 4;
      const delta =
        Math.abs(a.data[i] - b.data[j]) +
        Math.abs(a.data[i + 1] - b.data[j + 1]) +
        Math.abs(a.data[i + 2] - b.data[j + 2]);
      if (delta > 48) changed++;
    }
  rows.push({
    file,
    changed: ((changed / (width * height)) * 100).toFixed(1) + '%',
    height: `${a.height} → ${b.height}`,
  });
}
rows.sort((x, y) => Number.parseFloat(y.changed) - Number.parseFloat(x.changed));
for (const r of rows) console.log(`${r.changed.padStart(8)}  ${r.height.padEnd(14)}  ${r.file}`);
