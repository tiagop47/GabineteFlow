// Regenerates every raster PWA asset from public/favicon.svg and the design tokens.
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

// The opaque variants must use the source icon's own background, or the rounded art shows a seam.
function svgBackground(svg, fallback) {
  const match = svg.match(/<rect[^>]*\bfill="(#[0-9a-f]{3,8})"/i);
  return match?.[1] ?? fallback;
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
  await page.screenshot({ path, omitBackground: transparent, animations: 'disabled' });
}

async function main() {
  const svg = await readFile(join(publicDir, 'favicon.svg'), 'utf8');
  const tokens = await readFile(join(root, 'src', 'tokens.css'), 'utf8');
  const brand = readToken(tokens, 'color-brand-700');
  const brandDeep = readToken(tokens, 'color-brand-900');
  const canvas = readToken(tokens, 'color-canvas');
  const iconBackground = svgBackground(svg, brand);

  await mkdir(iconDir, { recursive: true });
  await mkdir(splashDir, { recursive: true });

  const browser = await chromium.launch({ channel: 'msedge' });
  const page = await browser.newPage({ deviceScaleFactor: 1 });

  // "any": the SVG's own rounded shape with transparent corners.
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

  // iOS masks the icon itself, so it must be an opaque square (82% art + brand backing).
  await render(
    page,
    svgDocument(svg, { background: iconBackground, iconRatio: 0.82 }),
    join(iconDir, 'apple-touch-icon.png'),
    {
      width: 180,
      height: 180,
    },
  );

  // Maskable: full-bleed brand background; the mark stays inside the 80% safe circle.
  for (const size of [192, 512]) {
    await render(
      page,
      svgDocument(svg, { background: iconBackground, iconRatio: 0.72 }),
      join(iconDir, `icon-maskable-${size}.png`),
      { width: size, height: size },
    );
  }

  // iOS standalone launch screens: no white flash before the app paints.
  for (const phone of IPHONES) {
    for (const scheme of ['light', 'dark']) {
      const background = scheme === 'light' ? canvas : brandDeep;
      const html = svgDocument(svg, {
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

  // The staff shell injects these tags at runtime; the API strips the manifest from public pages and
  // the script uses that as its gate. Keeping the device list here avoids a second source of truth.
  const template = await readFile(join(root, 'scripts', 'pwa-head.template.js'), 'utf8');
  const devices = IPHONES.map(
    ({ name, width, height, dpr }) =>
      `  { name: '${name}', width: ${width}, height: ${height}, dpr: ${dpr} },`,
  ).join('\n');
  const head = template.replace('/* __SPLASH_DEVICES__ */ []', `[\n${devices}\n]`);
  if (head === template) throw new Error('Missing splash placeholder in pwa-head.template.js');
  await writeFile(join(publicDir, 'pwa-head.js'), head);

  console.log(
    `Ícones em public/icons, ${IPHONES.length * 4} ecrãs de arranque em public/splash e public/pwa-head.js.`,
  );
}

await main();
