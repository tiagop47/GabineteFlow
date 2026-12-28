import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import postcss from 'postcss';
import tailwindcss from '@tailwindcss/postcss';

const frontend = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const output = path.resolve(
  frontend,
  '../backend/src/Hosts/GabineteFlow.Admin.Api/wwwroot/css/admin.css',
);
const source = path.join(frontend, 'scripts/admin.css');
const result = await postcss([tailwindcss({ base: frontend, optimize: true })]).process(
  await readFile(source, 'utf8'),
  { from: source, to: output },
);
await mkdir(path.dirname(output), { recursive: true });
await writeFile(output, result.css);
