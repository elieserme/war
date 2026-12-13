// The icons of the apps (iOS, Android, Windows, macOS, Linux), all from one drawing: the mark of
// docs/branding/favicon.svg (three rings on its 64 grid) in white, green and cyan, over the navy of the
// brand turning into its violet, with a cyan glow. Run when the brand changes:
//
//   node docs/branding/app-icons.mjs        (needs `npm install` in frontend/, and Edge or Chrome)
//
// It renders SVG with the Playwright of the frontend, so it needs no packages of its own, and writes:
//   mobile/assets/       icon.png (iOS and Android, 1024, full bleed: the systems round it),
//                        icon-dark.png and icon-tinted.png (the dark and tinted icons of iOS 18),
//                        adaptive-icon.png, adaptive-background.png, adaptive-monochrome.png (the
//                        layers of Android, the mark inside the safe circle), splash-icon.png
//   desktop/packaging/macos/icon.svg and icon-1024.png (the tile of macOS: 824 in 1024, with shadow)
//   desktop/packaging/windows/Assets/*  (the tiles and taskbar icons of the MSIX)
//   desktop/src/Decisao.Desktop/Assets/decisao.ico and decisao.png, desktop/packaging/linux/decisao.png
import { createRequire } from 'node:module';
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const require = createRequire(join(root, 'frontend/package.json'));
const { chromium } = require('playwright');

const NAVY = '#223170', WHITE = '#ffffff', GREEN = '#c6f56f', CYAN = '#83e7ee';

/** The three rings on the 64 grid of favicon.svg (centred on 32, 32); the small one a little bolder. */
const rings = (top, main, bottom, small = 1.7, bold = 1) =>
  `<circle cx="30.16" cy="15.77" r="2.92" stroke="${top}" stroke-width="${small * bold}"/>` +
  `<circle cx="37" cy="31.27" r="10.15" stroke="${main}" stroke-width="${4.92 * bold}"/>` +
  `<circle cx="21.51" cy="44.6" r="5.81" stroke="${bottom}" stroke-width="${2.81 * bold}"/>`;

const defs = `
  <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
    <stop offset="0" stop-color="#2a3a91"/><stop offset=".55" stop-color="#2b2f86"/><stop offset="1" stop-color="#7a45fb"/>
  </linearGradient>
  <radialGradient id="glow" cx=".15" cy=".95" r=".6">
    <stop offset="0" stop-color="${CYAN}" stop-opacity=".45"/><stop offset="1" stop-color="${CYAN}" stop-opacity="0"/>
  </radialGradient>
  <filter id="lift" x="-20%" y="-20%" width="140%" height="140%">
    <feDropShadow dx="0" dy="1.2" stdDeviation="1.4" flood-color="#0b1030" flood-opacity=".45"/>
  </filter>`;

/** The background: the gradient and the glow, on the 64 grid. */
const ground = `<rect width="64" height="64" fill="url(#bg)"/><rect width="64" height="64" fill="url(#glow)"/>`;
/** The mark, `scale` times its size, around the centre of the grid. */
const mark = (scale = 1, colours = [GREEN, WHITE, CYAN], lift = true, bold = 1) =>
  `<g transform="translate(32 32) scale(${scale}) translate(-32 -32)" fill="none"${lift ? ' filter="url(#lift)"' : ''}>${rings(...colours, 1.7, bold)}</g>`;

/** An SVG of `size` px drawing the 64 grid. */
const svg = (size, body, extraDefs = '') =>
  `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 64 64"><defs>${defs}${extraDefs}</defs>${body}</svg>`;

/** A tile with rounded corners (`inset` of the grid on each side), the icon of the desktops. */
const tile = (inset, radius, markScale = 1, shadow = false, lift = true, bold = 1) => {
  const s = 64 - inset * 2;
  const shape = `<rect x="${inset}" y="${inset}" width="${s}" height="${s}" rx="${radius}"/>`;
  const extra = `<clipPath id="tile">${shape}</clipPath>` +
    (shadow ? `<filter id="drop" x="-20%" y="-20%" width="140%" height="140%"><feDropShadow dx="0" dy=".6" stdDeviation=".7" flood-color="#000" flood-opacity=".3"/></filter>` : '');
  const inner = `<g transform="translate(${inset} ${inset}) scale(${s / 64})">${ground}${mark(markScale, undefined, lift, bold)}</g>`;
  return { extra, body: `${shadow ? `<g filter="url(#drop)">${shape.replace('/>', ' fill="#2b2f86"/>')}</g>` : ''}<g clip-path="url(#tile)">${inner}</g>` };
};

const out = (...p) => join(root, ...p);
const browser = await chromium.launch(process.platform === 'win32' ? { channel: 'msedge' } : {});
const page = await browser.newPage();

/** Renders an SVG to a PNG of width × height (the SVG is centred; transparent around it). */
async function png(markup, width, height = width) {
  await page.setViewportSize({ width, height });
  await page.setContent(`<html><body style="margin:0;background:transparent;display:grid;place-items:center;width:${width}px;height:${height}px">${markup}</body></html>`);
  return page.screenshot({ omitBackground: true, clip: { x: 0, y: 0, width, height } });
}
function save(file, bytes) {
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file, bytes);
  console.log(file.slice(root.length + 1));
}

// Mobile ---------------------------------------------------------------------------------------
const M = (f) => out('mobile/assets', f);
save(M('icon.png'), await png(svg(1024, ground + mark(1.12)), 1024));
// iOS 18: the dark icon over the system's dark ground, the tinted one in grey for the system to tint
save(M('icon-dark.png'), await png(svg(1024, mark(1.12)), 1024));
save(M('icon-tinted.png'), await png(svg(1024, mark(1.12, ['#c8c8c8', '#ffffff', '#c8c8c8'], false)), 1024));
// Android: the mark must stay in the circle of 66% the launchers keep (at 0.86 its farthest point is at
// 23.6 × 0.86 = 20.3 of 32, inside 21.1)
save(M('adaptive-icon.png'), await png(svg(1024, mark(0.86)), 1024));
save(M('adaptive-background.png'), await png(svg(1024, ground), 1024));
save(M('adaptive-monochrome.png'), await png(svg(1024, mark(0.86, [WHITE, WHITE, WHITE], false)), 1024));
save(M('splash-icon.png'), await png(svg(1024, mark(1.3, [GREEN, WHITE, CYAN], false)), 1024));

// macOS: a tile of 824 in 1024 with the radius and the shadow of the system's icons ------------------
const mac = tile(6.25, 11.6, 1.05, true);
const macSvg = svg(1024, mac.body, mac.extra).replace('<defs>', '<!-- Generated by docs/branding/app-icons.mjs: do not edit. --><defs>');
save(out('desktop/packaging/macos/icon.svg'), macSvg + '\n');
save(out('desktop/packaging/macos/icon-1024.png'), await png(macSvg, 1024));

// Windows and Linux: the tile on its own, transparent around (Windows 11 shows icons unplated) ----------
/** The tile at a pixel size: the small sizes fill more of the square and lose the lift. */
const desk = (size) => {
  const small = size <= 32;
  // below 32 px the rings get bolder, or the small ones fade into the ground
  const t = tile(small ? 1 : 3, small ? 12 : 13, small ? 1.18 : 1.08, false, !small, size <= 24 ? 1.45 : size <= 32 ? 1.2 : 1);
  return svg(size, t.body, t.extra);
};
const W = (f) => out('desktop/packaging/windows/Assets', f);
for (const scale of [100, 200]) {
  const k = scale / 100;
  save(W(`StoreLogo.scale-${scale}.png`), await png(desk(50 * k), 50 * k));
  save(W(`Square44x44Logo.scale-${scale}.png`), await png(desk(44 * k), 44 * k));
  save(W(`Square150x150Logo.scale-${scale}.png`), await png(desk(Math.round(150 * k * 0.6)), 150 * k));
  save(W(`Wide310x150Logo.scale-${scale}.png`), await png(desk(Math.round(150 * k * 0.6)), 310 * k, 150 * k));
}
for (const size of [16, 24, 32, 48, 256]) {
  const bytes = await png(desk(size), size);
  save(W(`Square44x44Logo.targetsize-${size}.png`), bytes);
  save(W(`Square44x44Logo.targetsize-${size}_altform-unplated.png`), bytes);
}
save(out('desktop/packaging/linux/decisao.png'), await png(desk(256), 256));
save(out('desktop/src/Decisao.Desktop/Assets/decisao.png'), await png(desk(256), 256));

// The .ico of the window and the .exe: every size as PNG inside (Vista and later read them)
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
const images = [];
for (const size of sizes) images.push(await png(desk(size), size));
const header = Buffer.alloc(6 + 16 * sizes.length);
header.writeUInt16LE(0, 0); header.writeUInt16LE(1, 2); header.writeUInt16LE(sizes.length, 4);
let offset = header.length;
sizes.forEach((size, i) => {
  const e = 6 + 16 * i;
  header.writeUInt8(size === 256 ? 0 : size, e); header.writeUInt8(size === 256 ? 0 : size, e + 1);
  header.writeUInt16LE(1, e + 4); header.writeUInt16LE(32, e + 6);
  header.writeUInt32LE(images[i].length, e + 8); header.writeUInt32LE(offset, e + 12);
  offset += images[i].length;
});
save(out('desktop/src/Decisao.Desktop/Assets/decisao.ico'), Buffer.concat([header, ...images]));

await browser.close();
