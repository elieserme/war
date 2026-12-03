// The releases of the desktop app (docs/12 §11): 32-bit build, Inno Setup installer, the manifest
// latest.json signed twice, with Ed25519 (latest.json.sig) and with the post-quantum ML-DSA-65 of
// FIPS 204 (latest.json.mldsa.sig), and the publication on GitHub Releases of decisao/atende-windows
// (public, only the release files). The app reads
// https://github.com/decisao/atende-windows/releases/latest/download/latest.json, checks both
// signatures with the public keys built into it (src/app/uupdate.pas) and the SHA-256 of the
// installer. ML-DSA needs Node 24.7 or newer (its OpenSSL 3.5); Ed25519 alone runs on any Node.
//
//   node tools/release.mjs keygen            makes the Ed25519 signing key (once; keep a backup of it)
//   node tools/release.mjs pubkey            the public key of that key, for uupdate.pas
//   node tools/release.mjs keygen-mldsa      makes the ML-DSA-65 signing key (once; keep a backup of
//                                            it) and writes its public key in uupdate.pas
//   node tools/release.mjs pubkey-mldsa      the public ML-DSA-65 key of that key
//   node tools/release.mjs selftest <dir>    signs a manifest with throwaway keys of both kinds, for
//                                            the tests of the app (DESKTOP_SIGNTEST_DIR, in the CI)
//   node tools/release.mjs version 0.2.0     writes the version in the source (build does it too)
//   node tools/release.mjs current           the version in the source
//
// The usual release is the CI (.github/workflows/desktop.yml): the "Run workflow" button picks the
// next version from the last tag desktop-v*, builds, signs, publishes and tags the commit.
//   node tools/release.mjs build 0.2.0 "notes"   version, Release build, installer, signed manifest
//   node tools/release.mjs publish 0.2.0     the GitHub release (gh, with your login)
//
// The private keys live outside the repository: DECISAO_RELEASE_KEY or
// %USERPROFILE%\.decisao\desktop-release-ed25519.pem, and DECISAO_RELEASE_MLDSA_KEY or
// %USERPROFILE%\.decisao\desktop-release-mldsa65.pem. Never commit them.

import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const Repo = "decisao/atende-windows";
const Desktop = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const KeyFile = process.env.DECISAO_RELEASE_KEY || path.join(os.homedir(), ".decisao", "desktop-release-ed25519.pem");
const MLDSAKeyFile = process.env.DECISAO_RELEASE_MLDSA_KEY || path.join(os.homedir(), ".decisao", "desktop-release-mldsa65.pem");
const UpdateUnit = path.join(Desktop, "src", "app", "uupdate.pas");
const Lazbuild = process.env.LAZBUILD || "C:/lazarus/lazbuild.exe";
const Iscc = process.env.ISCC || path.join(process.env.LOCALAPPDATA || "", "Programs", "Inno Setup 6", "ISCC.exe");

const fail = (message) => {
  console.error(message);
  process.exit(1);
};

const rawPublic = (key) => crypto.createPublicKey(key).export({ type: "spki", format: "der" }).subarray(-32).toString("base64");

const privateKey = () => {
  if (!fs.existsSync(KeyFile)) fail(`No signing key at ${KeyFile}: run "node tools/release.mjs keygen" first.`);
  return crypto.createPrivateKey(fs.readFileSync(KeyFile));
};

// ML-DSA-65 (FIPS 204): a public key of 1952 bytes, whose SPKI (DER) is these 22 bytes and the key
const MLDSA = "ml-dsa-65";
const MLDSAPublicSize = 1952;
const MLDSASpkiHeader = Buffer.from("308207b2300b0609608648016503040312038207a100", "hex");
const noMLDSA = () =>
  fail(`This Node (${process.version}, OpenSSL ${process.versions.openssl}) has no ML-DSA: use Node 24.7 or newer.`);

const generateMLDSA = () => {
  try {
    return crypto.generateKeyPairSync(MLDSA).privateKey;
  } catch {
    return noMLDSA();
  }
};

const rawMLDSAPublic = (key) => {
  const der = crypto.createPublicKey(key).export({ type: "spki", format: "der" });
  if (der.length !== MLDSASpkiHeader.length + MLDSAPublicSize || !der.subarray(0, MLDSASpkiHeader.length).equals(MLDSASpkiHeader))
    fail("The ML-DSA key is not ML-DSA-65.");
  return der.subarray(MLDSASpkiHeader.length).toString("base64");
};

const mldsaPublicKey = (base64) =>
  crypto.createPublicKey({ key: Buffer.concat([MLDSASpkiHeader, Buffer.from(base64, "base64")]), format: "der", type: "spki" });

const mldsaPrivateKey = () => {
  if (!fs.existsSync(MLDSAKeyFile)) fail(`No ML-DSA signing key at ${MLDSAKeyFile}: run "node tools/release.mjs keygen-mldsa" first.`);
  let key;
  try {
    key = crypto.createPrivateKey(fs.readFileSync(MLDSAKeyFile));
  } catch {
    return noMLDSA();
  }
  if (key.asymmetricKeyType !== MLDSA) fail(`${MLDSAKeyFile} is not an ML-DSA-65 key.`);
  return key;
};

const ed25519PublicKey = (base64) =>
  crypto.createPublicKey({
    key: Buffer.concat([Buffer.from("302a300506032b6570032100", "hex"), Buffer.from(base64, "base64")]),
    format: "der", type: "spki",
  });

// The keys the app trusts, as written in uupdate.pas
const updateSource = () => fs.readFileSync(UpdateUnit, "utf8");

const embeddedKey = () => {
  const found = /PublisherKey\s*=\s*'([^']*)'/.exec(updateSource());
  if (!found) fail("PublisherKey not found in src/app/uupdate.pas.");
  return found[1];
};

// PublisherMLDSAKey = '...' + '...'; (the base64 in pieces, a line each); '' before keygen-mldsa
const MLDSAConstant = /PublisherMLDSAKey\s*=\s*((?:'[^']*'\s*\+?\s*)+);/;

const embeddedMLDSAKey = () => {
  const found = MLDSAConstant.exec(updateSource());
  if (!found) fail("PublisherMLDSAKey not found in src/app/uupdate.pas.");
  return [...found[1].matchAll(/'([^']*)'/g)].map((piece) => piece[1]).join("");
};

const writeEmbeddedMLDSAKey = (base64) =>
  rewrite(UpdateUnit, (text) => {
    if (!MLDSAConstant.test(text)) fail("PublisherMLDSAKey not found in src/app/uupdate.pas.");
    const pieces = base64.match(/.{1,96}/g).map((piece) => `    '${piece}'`).join(" +\n");
    return text.replace(MLDSAConstant, `PublisherMLDSAKey =\n${pieces};`);
  });

// The two signatures of a manifest, as written next to it (base64 and a newline)
const signManifest = (text, key, mldsaKey) => ({
  ed25519: crypto.sign(null, Buffer.from(text), key).toString("base64") + "\n",
  mldsa: crypto.sign(null, Buffer.from(text), mldsaKey).toString("base64") + "\n",
});

// True when both signatures are of the keys (base64, as in uupdate.pas)
const signedBy = (text, signature, mldsaSignature, key, mldsaKey) =>
  mldsaKey !== "" &&
  crypto.verify(null, text, ed25519PublicKey(key), Buffer.from(signature.trim(), "base64")) &&
  crypto.verify(null, text, mldsaPublicKey(mldsaKey), Buffer.from(mldsaSignature.trim(), "base64"));

const checkVersion = (version) => {
  if (!/^\d{1,4}\.\d{1,4}\.\d{1,4}$/.test(version || "")) fail("The version is major.minor.patch, as 0.2.0.");
  return version;
};

const paths = (version) => {
  const out = path.join(Desktop, "release", version);
  return {
    out,
    setup: path.join(out, `decisao-setup-${version}.exe`),
    manifest: path.join(out, "latest.json"),
    signature: path.join(out, "latest.json.sig"),
    mldsaSignature: path.join(out, "latest.json.mldsa.sig"),
  };
};

// The text files keep their line endings
const rewrite = (file, change) => {
  const text = fs.readFileSync(file, "utf8");
  const crlf = text.includes("\r\n");
  let next = change(text.replace(/\r\n/g, "\n"));
  if (crlf) next = next.replace(/\n/g, "\r\n");
  fs.writeFileSync(file, next);
};

const setVersion = (version) => {
  const [major, minor, revision] = version.split(".");
  fs.writeFileSync(path.join(Desktop, "src", "app", "version.inc"), `'${version}'\n`);
  // The version of the exe (its properties in Windows)
  rewrite(path.join(Desktop, "decisao.lpi"), (text) => {
    const start = text.indexOf("<VersionInfo>");
    const end = text.indexOf("</VersionInfo>");
    if (start < 0 || end < 0) fail("VersionInfo not found in decisao.lpi.");
    let block = text.slice(start, end).replace(/\n\s*<(MajorVersionNr|MinorVersionNr|RevisionNr|BuildNr) Value="\d+"\/>/g, "");
    const numbers = [["MajorVersionNr", major], ["MinorVersionNr", minor], ["RevisionNr", revision]]
      .filter(([, value]) => value !== "0")
      .map(([name, value]) => `\n      <${name} Value="${value}"/>`)
      .join("");
    block = block.replace(/(<UseVersionInfo Value="True"\/>)/, `$1${numbers}`);
    return text.slice(0, start) + block + text.slice(end);
  });
};

const run = (file, args) => {
  console.log(`> ${path.basename(file)} ${args.join(" ")}`);
  execFileSync(file, args, { cwd: Desktop, stdio: "inherit" });
};

const [command, version, notes] = process.argv.slice(2);

if (command === "keygen") {
  if (fs.existsSync(KeyFile)) fail(`${KeyFile} already exists; it is not replaced (the installed apps trust its public key).`);
  const { privateKey: key } = crypto.generateKeyPairSync("ed25519");
  fs.mkdirSync(path.dirname(KeyFile), { recursive: true });
  fs.writeFileSync(KeyFile, key.export({ type: "pkcs8", format: "pem" }), { mode: 0o600 });
  console.log(`Signing key written to ${KeyFile}. Keep a backup: without it no update can reach the installed apps.`);
  console.log(`PublisherKey = '${rawPublic(key)}'`);
} else if (command === "pubkey") {
  console.log(rawPublic(privateKey()));
} else if (command === "keygen-mldsa") {
  if (fs.existsSync(MLDSAKeyFile)) fail(`${MLDSAKeyFile} already exists; it is not replaced (the installed apps trust its public key).`);
  const key = generateMLDSA();
  fs.mkdirSync(path.dirname(MLDSAKeyFile), { recursive: true });
  fs.writeFileSync(MLDSAKeyFile, key.export({ type: "pkcs8", format: "pem" }), { mode: 0o600 });
  writeEmbeddedMLDSAKey(rawMLDSAPublic(key));
  console.log(`ML-DSA-65 signing key written to ${MLDSAKeyFile}. Keep a backup: without it no update can reach the apps that trust it.`);
  console.log("Its public key is now PublisherMLDSAKey in src/app/uupdate.pas: commit it.");
  console.log("For the releases of the CI: the whole PEM file in the secret DESKTOP_RELEASE_MLDSA_KEY.");
} else if (command === "pubkey-mldsa") {
  console.log(rawMLDSAPublic(mldsaPrivateKey()));
} else if (command === "selftest") {
  // Throwaway keys of both kinds and a manifest signed as build signs it, for the app to check
  // (tests/testupdate.pas, TheReleaseToolSignsAsTheApp)
  if (!version) fail("Usage: node tools/release.mjs selftest <dir>");
  const dir = path.resolve(version);
  const key = crypto.generateKeyPairSync("ed25519").privateKey;
  const mldsaKey = generateMLDSA();
  const text = JSON.stringify({
    version: "0.0.1",
    url: `https://github.com/${Repo}/releases/download/v0.0.1/decisao-setup-0.0.1.exe`,
    sha256: crypto.createHash("sha256").update("selftest").digest("hex"),
    size: 8,
    notes: "Assinaturas do release.mjs, conferidas pelo app.",
    publishedAt: new Date().toISOString(),
  }, null, 2) + "\n";
  const signatures = signManifest(text, key, mldsaKey);
  const keys = [rawPublic(key), rawMLDSAPublic(mldsaKey)];
  if (!signedBy(Buffer.from(text), signatures.ed25519, signatures.mldsa, ...keys)) fail("The signatures of node do not check in node.");
  if (signedBy(Buffer.from(text + " "), signatures.ed25519, signatures.mldsa, ...keys)) fail("A changed manifest checks in node.");
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, "latest.json"), text);
  fs.writeFileSync(path.join(dir, "latest.json.sig"), signatures.ed25519);
  fs.writeFileSync(path.join(dir, "latest.json.mldsa.sig"), signatures.mldsa);
  fs.writeFileSync(path.join(dir, "keys.txt"), keys.join("\n") + "\n");
  console.log(`Signed with throwaway Ed25519 and ML-DSA-65 keys in ${dir} (Node ${process.version}, OpenSSL ${process.versions.openssl}).`);
} else if (command === "version") {
  setVersion(checkVersion(version));
  console.log(`Version ${version} in src/app/version.inc and decisao.lpi. Commit, then: git tag -a desktop-v${version} -m "notes" && git push origin desktop-v${version}`);
} else if (command === "current") {
  // The version of the source (the CI compares it with the tag)
  console.log(/'([^']*)'/.exec(fs.readFileSync(path.join(Desktop, "src", "app", "version.inc"), "utf8"))[1]);
} else if (command === "build") {
  checkVersion(version);
  const key = privateKey();
  if (rawPublic(key) !== embeddedKey()) fail(`The key at ${KeyFile} is not the one in uupdate.pas: the apps would refuse this release.`);
  if (embeddedMLDSAKey() === "") fail('No PublisherMLDSAKey in uupdate.pas: run "node tools/release.mjs keygen-mldsa" and commit it.');
  const mldsaKey = mldsaPrivateKey();
  if (rawMLDSAPublic(mldsaKey) !== embeddedMLDSAKey())
    fail(`The ML-DSA key at ${MLDSAKeyFile} is not the one in uupdate.pas: the apps would refuse this release.`);
  if (!fs.existsSync(Iscc)) fail(`Inno Setup 6 not found at ${Iscc} (set ISCC).`);
  const p = paths(version);
  setVersion(version);
  run(Lazbuild, ["-B", "--build-mode=Release", "decisao.lpi"]);
  fs.mkdirSync(p.out, { recursive: true });
  run(Iscc, ["/Q", `/DAppVersion=${version}`, `/O${p.out}`, path.join("installer", "decisao.iss")]);
  const setup = fs.readFileSync(p.setup);
  const manifest = {
    version,
    url: `https://github.com/${Repo}/releases/download/v${version}/${path.basename(p.setup)}`,
    sha256: crypto.createHash("sha256").update(setup).digest("hex"),
    size: setup.length,
    notes: notes || "",
    publishedAt: new Date().toISOString(),
  };
  const text = JSON.stringify(manifest, null, 2) + "\n";
  const signatures = signManifest(text, key, mldsaKey);
  fs.writeFileSync(p.manifest, text);
  fs.writeFileSync(p.signature, signatures.ed25519);
  fs.writeFileSync(p.mldsaSignature, signatures.mldsa);
  console.log(`\n${p.setup}\n${manifest.size} bytes, sha256 ${manifest.sha256}\nSigned manifest (Ed25519 and ML-DSA-65): ${p.manifest}`);
  console.log(`Publish with: node tools/release.mjs publish ${version}`);
} else if (command === "publish") {
  checkVersion(version);
  const p = paths(version);
  for (const file of [p.setup, p.manifest, p.signature, p.mldsaSignature])
    if (!fs.existsSync(file)) fail(`${file} is missing: run "build ${version}" first.`);
  const manifest = JSON.parse(fs.readFileSync(p.manifest, "utf8"));
  if (embeddedMLDSAKey() === "") fail('No PublisherMLDSAKey in uupdate.pas: run "node tools/release.mjs keygen-mldsa" and commit it.');
  let signed;
  try {
    signed = signedBy(fs.readFileSync(p.manifest), fs.readFileSync(p.signature, "utf8"), fs.readFileSync(p.mldsaSignature, "utf8"),
      embeddedKey(), embeddedMLDSAKey());
  } catch (error) {
    fail(`The signatures of latest.json could not be checked (${error.message}); ML-DSA needs Node 24.7 or newer.`);
  }
  if (!signed) fail("The signatures of latest.json do not match the keys of the app.");
  run("gh", ["release", "create", `v${version}`, "--repo", Repo, "--title", `decisao.net ${version}`,
    "--notes", manifest.notes || `decisao.net ${version}`, "--latest", p.setup, p.manifest, p.signature, p.mldsaSignature]);
} else {
  fail("Usage: node tools/release.mjs keygen | pubkey | keygen-mldsa | pubkey-mldsa | selftest <dir> | version <version> | current | build <version> [notes] | publish <version>");
}
