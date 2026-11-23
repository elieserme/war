// The icons of the desktop app (docs/12 §6): the Phosphor duotone icons of the frontend, as PNG in
// each size the image lists use, and res/icons.lrs, the Lazarus resource the app loads them from.
//
//   node desktop/tools/icons.mjs        (needs `npm install` in frontend/ and Microsoft Edge)
//
// It uses the frontend's node_modules (@phosphor-icons/react, react-dom, @playwright/test), so the
// desktop has no packages of its own. The stroke is the gray of the text and the second tone is the
// primary violet, as in the frontend's menu (frontend/src/styles/globals.css).
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { mkdirSync, readdirSync, rmSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const desktop = resolve(here, '..');
const frontend = resolve(desktop, '../frontend');
const require = createRequire(join(frontend, 'package.json'));

const React = require('react');
const { renderToStaticMarkup } = require('react-dom/server');
const { chromium } = require('@playwright/test');
const phosphor = await import(pathToFileURL(join(frontend, 'node_modules/@phosphor-icons/react/dist/index.es.js')).href);

/** The name in the app (uIcons) → the Phosphor icon. */
const ICONS = {
  cart: 'ShoppingCartIcon',
  wrench: 'WrenchIcon',
  package: 'PackageIcon',
  queue: 'CloudArrowUpIcon',
  synced: 'CloudCheckIcon',
  offline: 'CloudSlashIcon',
  warning: 'WarningIcon',
  signout: 'SignOutIcon',
  store: 'StorefrontIcon',
  user: 'UserCircleIcon',
  refresh: 'ArrowsClockwiseIcon',
  building: 'BuildingsIcon',
  key: 'KeyIcon',
};
const SIZES = [16, 20, 24, 32, 40, 48, 64];
const STROKE = '#374151';
const TONE = 'oklch(0.541 0.2 293)';

const out = join(desktop, 'res/icons');
rmSync(out, { recursive: true, force: true });
mkdirSync(out, { recursive: true });

const svg = (name, size) => {
  const Icon = phosphor[ICONS[name]];
  if (!Icon) throw new Error(`no Phosphor icon ${ICONS[name]}`);
  return renderToStaticMarkup(React.createElement(Icon, { weight: 'duotone', size, color: STROKE })).replace(
    /opacity="0.2"/g,
    `style="fill:${TONE};opacity:0.35"`,
  );
};

const browser = await chromium.launch({ channel: 'msedge' });
const page = await browser.newPage({ deviceScaleFactor: 1 });
for (const name of Object.keys(ICONS)) {
  for (const size of SIZES) {
    await page.setContent(`<body style="margin:0;background:transparent"><div id="i" style="display:inline-block;width:${size}px;height:${size}px">${svg(name, size)}</div></body>`);
    await page.locator('#i').screenshot({ path: join(out, `${name}_${size}.png`), omitBackground: true });
  }
}
await browser.close();

// The Lazarus resource: lazres names each one by its file name without the extension
const files = readdirSync(out).filter((file) => file.endsWith('.png')).sort();
execFileSync(process.env.LAZRES ?? 'C:/lazarus/tools/lazres.exe', [join(desktop, 'res/icons.lrs'), ...files.map((file) => join(out, file))], { stdio: 'inherit' });
console.log(`${files.length} icons`);
