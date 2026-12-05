import { readFile, writeFile } from 'node:fs/promises';

const revision = process.env['DEPLOY_REVISION'] ?? 'development';
if (!/^[a-zA-Z0-9._-]+$/.test(revision)) throw new Error('Invalid deployment revision');
const index = new URL('../dist/web/browser/index.html', import.meta.url);
const html = await readFile(index, 'utf8');
// The staff head script is not content-hashed; the revision query keeps an update from serving a
// cached copy with an old splash list.
await writeFile(
  index,
  html
    .replace('</head>', `<meta name="gf-revision" content="${revision}"></head>`)
    .replace('src="pwa-head.js"', `src="pwa-head.js?v=${revision}"`),
);
