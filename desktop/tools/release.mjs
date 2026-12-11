// The signed manifest of the updates of the AppImage (docs/12 §11).
//
//   node desktop/tools/release.mjs keygen
//       Creates the signing key once (ECDSA P-256), in %USERPROFILE%\.decisao\desktop-update-p256.pem
//       (or DECISAO_UPDATE_KEY_FILE), OUT of the repository and with a backup: without it no update
//       reaches the AppImages installed, and a new key asks each one to be replaced by hand. Prints
//       the public key, which goes to Updater.PublisherKey, and the line of the secret of the CI.
//
//   node desktop/tools/release.mjs manifest <version> <file> <url> [notes]
//       Writes latest.json (version, url, sha256, size, notes, publishedAt) and latest.json.sig (the
//       signature r||s in base64) next to <file>. The key comes from DESKTOP_UPDATE_KEY (the PEM, as
//       in the CI) or the file of keygen. Refuses a key that is not the one of the app.
import { createHash, createPrivateKey, createPublicKey, generateKeyPairSync, sign } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const keyFile = process.env.DECISAO_UPDATE_KEY_FILE ?? join(homedir(), '.decisao', 'desktop-update-p256.pem');
const updater = resolve(here, '../src/Decisao.Desktop.Core/Platform/Updater.cs');

const [command, ...args] = process.argv.slice(2);

/** The public key embedded in the app (Updater.PublisherKey), without the spaces of the C# raw string. */
function embeddedKey() {
  const text = readFileSync(updater, 'utf8');
  const match = text.match(/-----BEGIN PUBLIC KEY-----[\s\S]*?-----END PUBLIC KEY-----/);
  if (!match) throw new Error('Updater.PublisherKey not found');
  return match[0].split(/\r?\n/).map((line) => line.trim()).join('\n');
}

function privateKey() {
  const pem = process.env.DESKTOP_UPDATE_KEY ?? (existsSync(keyFile) ? readFileSync(keyFile, 'utf8') : null);
  if (!pem) throw new Error(`no key: set DESKTOP_UPDATE_KEY or run keygen (${keyFile})`);
  const key = createPrivateKey(pem);
  const pub = createPublicKey(key).export({ type: 'spki', format: 'pem' }).toString().trim();
  if (pub !== embeddedKey()) throw new Error('the key is not the one of the app (Updater.PublisherKey)');
  return key;
}

if (command === 'keygen') {
  if (existsSync(keyFile)) throw new Error(`${keyFile} exists: the app already has a key`);
  const { privateKey: key, publicKey } = generateKeyPairSync('ec', { namedCurve: 'P-256' });
  mkdirSync(dirname(keyFile), { recursive: true });
  writeFileSync(keyFile, key.export({ type: 'pkcs8', format: 'pem' }), { mode: 0o600 });
  console.log(`private key: ${keyFile} (back it up; it is the secret DESKTOP_UPDATE_KEY of the CI)`);
  console.log(publicKey.export({ type: 'spki', format: 'pem' }).toString().trim());
} else if (command === 'manifest') {
  const [version, file, url, notes = ''] = args;
  if (!/^\d+\.\d+\.\d+$/.test(version ?? '') || !file || !url?.startsWith('https://')) {
    throw new Error('usage: manifest <x.y.z> <file> <https url> [notes]');
  }
  const bytes = readFileSync(file);
  const manifest = JSON.stringify(
    {
      version,
      url,
      sha256: createHash('sha256').update(bytes).digest('hex'),
      size: statSync(file).size,
      notes,
      publishedAt: new Date().toISOString(),
    },
    null,
    2,
  );
  const out = join(dirname(resolve(file)), 'latest.json');
  writeFileSync(out, manifest);
  writeFileSync(`${out}.sig`, sign('sha256', Buffer.from(manifest), { key: privateKey(), dsaEncoding: 'ieee-p1363' }).toString('base64'));
  console.log(`${basename(out)} and ${basename(out)}.sig for ${basename(file)} ${version}`);
} else {
  console.log('usage: release.mjs keygen | manifest <version> <file> <url> [notes]');
  process.exit(1);
}
