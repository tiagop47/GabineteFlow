// Regenerates every raster PWA asset from public/app-icon-source.svg and the design tokens.
// Run with `npm run pwa:assets` after replacing the SVG; no other file changes are needed.
// Chromium (Edge) is used only as an SVG rasterizer, so no extra image dependency is added.
import { chromium } from '@playwright/test';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const publicDir = join(root, 'public');
const iconDir = join(publicDir, 'icons');
const splashDir = join(publicDir, 'splash');

const IPHONES = [
  { name: 'iphone-air', width: 420, height: 912, dpr: 3 },
  { name: 'ipad-mini', width: 744, height: 1133, dpr: 2 },
  { name: 'ipad', width: 810, height: 1080, dpr: 2 },
  { name: 'ipad-air', width: 820, height: 1180, dpr: 2 },
  { name: 'ipad-pro-11', width: 834, height: 1194, dpr: 2 },
  { name: 'ipad-pro-13', width: 1032, height: 1376, dpr: 2 },
  { name: 'ipad-pro-12', width: 1024, height: 1366, dpr: 2 },
  { name: 'iphone-se', width: 320, height: 568, dpr: 2 },
  { name: 'iphone-8', width: 375, height: 667, dpr: 2 },
  { name: 'iphone-8-plus', width: 414, height: 736, dpr: 3 },
  { name: 'iphone-x', width: 375, height: 812, dpr: 3 },
  { name: 'iphone-11', width: 414, height: 896, dpr: 2 },
  { name: 'iphone-11-pro-max', width: 414, height: 896, dpr: 3 },
  { name: 'iphone-12', width: 390, height: 844, dpr: 3 },
  { name: 'iphone-14-pro', width: 393, height: 852, dpr: 3 },
  { name: 'iphone-14-plus', width: 430, height: 932, dpr: 3 },
  { name: 'iphone-16-pro', width: 402, height: 874, dpr: 3 },
  { name: 'iphone-16-pro-max', width: 440, height: 956, dpr: 3 },
];

function readToken(css, name) {
  const match = css.match(new RegExp(`--${name}:\\s*(#[0-9a-f]{6})`, 'i'));
  if (!match) throw new Error(`Missing --${name} in src/tokens.css`);
  return match[1];
}

function svgDocument(svg, { background, iconRatio = 1, iconSize } = {}) {
  const encoded = Buffer.from(svg).toString('base64');
  const size = iconSize ? `${iconSize}px` : `${iconRatio * 100}%`;
  return `<!doctype html><html><head><style>
    html, body { margin: 0; width: 100%; height: 100%; }
    body {
      display: grid;
      place-items: center;
      background: ${background ?? 'transparent'};
    }
    img { display: block; width: ${size}; height: ${size}; object-fit: contain; }
  </style></head><body><img src="data:image/svg+xml;base64,${encoded}" alt=""></body></html>`;
}

async function render(page, html, path, { width, height, transparent = false }) {
  await page.setViewportSize({ width, height });
  await page.setContent(html, { waitUntil: 'load' });
  await page
    .locator('img')
    .evaluateAll((images) => Promise.all(images.map((image) => image.decode())));
  await page.screenshot({ path, omitBackground: transparent, animations: 'disabled' });
}

async function main() {
  const svg = await readFile(join(publicDir, 'app-icon-source.svg'), 'utf8');
  const tokens = await readFile(join(root, 'src', 'tokens.css'), 'utf8');
  const brandDeep = readToken(tokens, 'color-brand-900');
  const canvas = readToken(tokens, 'color-canvas');
  const symbol = svg.replace(/<rect\b[^>]*\/>/, '');
  const maskable = svg.replace(
    /(<path[\s\S]*)(<\/svg>)/,
    '<g transform="translate(51.2 51.2) scale(.9)">$1</g>$2',
  );
  const favicon = svg
    .replace(/(<rect width="1024"[\s\S]*)(<\/svg>)/, '<g clip-path="url(#rounded)">$1</g>$2')
    .replace(
      '<defs>',
      '<defs><clipPath id="rounded"><rect width="1024" height="1024" rx="224"/></clipPath>',
    );
  await writeFile(join(publicDir, 'favicon.svg'), favicon);

  await mkdir(iconDir, { recursive: true });
  await mkdir(splashDir, { recursive: true });

  const browser = await chromium.launch({ channel: 'msedge' });
  const page = await browser.newPage({ deviceScaleFactor: 1 });
  await page.setContent(svgDocument(favicon));
  await page.locator('img').evaluate((image) => image.decode());

  // Full-bleed icons let each launcher apply its own mask.
  await render(page, svgDocument(svg), join(iconDir, 'icon-192.png'), {
    width: 192,
    height: 192,
    transparent: true,
  });
  await render(page, svgDocument(svg), join(iconDir, 'icon-512.png'), {
    width: 512,
    height: 512,
    transparent: true,
  });

  // iOS applies its own rounded mask to the opaque source.
  await render(page, svgDocument(svg), join(iconDir, 'apple-touch-icon.png'), {
    width: 180,
    height: 180,
  });

  // Maskable: full-bleed brand background; the mark stays inside the 80% safe circle.
  for (const size of [192, 512]) {
    await render(page, svgDocument(maskable), join(iconDir, `icon-maskable-${size}.png`), {
      width: size,
      height: size,
    });
  }

  // iOS standalone launch screens: no white flash before the app paints.
  for (const phone of IPHONES) {
    for (const scheme of ['light', 'dark']) {
      const background = scheme === 'light' ? canvas : brandDeep;
      const html = svgDocument(symbol, {
        background,
        iconSize: Math.round(96 * phone.dpr),
      });
      for (const orientation of ['portrait', 'landscape']) {
        const width = orientation === 'portrait' ? phone.width : phone.height;
        const height = orientation === 'portrait' ? phone.height : phone.width;
        const suffix = `${phone.name}-${width}x${height}-${phone.dpr}-${orientation}-${scheme}.png`;
        await render(page, html, join(splashDir, suffix), {
          width: width * phone.dpr,
          height: height * phone.dpr,
        });
      }
    }
  }

  await browser.close();

  // Static links are required: iOS reads them before the installed application runs JavaScript.
  const links = [];
  for (const phone of IPHONES) {
    for (const scheme of ['light', 'dark']) {
      for (const orientation of ['portrait', 'landscape']) {
        const width = orientation === 'portrait' ? phone.width : phone.height;
        const height = orientation === 'portrait' ? phone.height : phone.width;
        const suffix = `${phone.name}-${width}x${height}-${phone.dpr}-${orientation}-${scheme}.png`;
        const media = `(device-width: ${phone.width}px) and (device-height: ${phone.height}px) and (-webkit-device-pixel-ratio: ${phone.dpr}) and (orientation: ${orientation}) and (prefers-color-scheme: ${scheme})`;
        links.push(
          `    <link rel="apple-touch-startup-image" href="splash/${suffix}" media="${media}" />`,
        );
      }
    }
  }
  const index = join(root, 'src', 'index.html');
  const html = await readFile(index, 'utf8');
  if (!html.includes('<!-- pwa-startup-images:start -->'))
    throw new Error('Missing static splash marker');
  await writeFile(
    index,
    html.replace(
      /<!-- pwa-startup-images:start -->[\s\S]*?<!-- pwa-startup-images:end -->/,
      `<!-- pwa-startup-images:start -->\n${links.join('\n')}\n    <!-- pwa-startup-images:end -->`,
    ),
  );
  console.log(`Generated icons, favicon and ${links.length} static startup images.`);
}

await main();
