import { readFile, writeFile } from 'node:fs/promises';

const revision = process.env['DEPLOY_REVISION'] ?? 'development';
if (!/^[a-zA-Z0-9._-]+$/.test(revision)) throw new Error('Invalid deployment revision');
const index = new URL('../dist/web/browser/index.html', import.meta.url);
const html = await readFile(index, 'utf8');
await writeFile(
  index,
  html.replace('</head>', `<meta name="gf-revision" content="${revision}"></head>`),
);
