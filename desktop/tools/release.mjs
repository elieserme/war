// The releases of the desktop app (docs/12 §11): 32-bit build, Inno Setup installer, the manifest
// latest.json signed with Ed25519, and the publication on GitHub Releases of decisao/atende-windows
// (public, only the release files). The app reads
// https://github.com/decisao/atende-windows/releases/latest/download/latest.json, checks the
// signature with the public key built into it (src/app/uupdate.pas) and the SHA-256 of the installer.
//
//   node tools/release.mjs keygen            makes the signing key (once; keep a backup of it)
//   node tools/release.mjs pubkey            the public key of that key, for uupdate.pas
//   node tools/release.mjs version 0.2.0     writes the version in the source (build does it too)
//   node tools/release.mjs current           the version in the source
//
// The usual release is the CI (.github/workflows/desktop.yml): the "Run workflow" button picks the
// next version from the last tag desktop-v*, builds, signs, publishes and tags the commit.
//   node tools/release.mjs build 0.2.0 "notes"   version, Release build, installer, signed manifest
//   node tools/release.mjs publish 0.2.0     the GitHub release (gh, with your login)
//
// The private key lives outside the repository: DECISAO_RELEASE_KEY or
// %USERPROFILE%\.decisao\desktop-release-ed25519.pem. Never commit it.

import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const Repo = "decisao/atende-windows";
const Desktop = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const KeyFile = process.env.DECISAO_RELEASE_KEY || path.join(os.homedir(), ".decisao", "desktop-release-ed25519.pem");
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

// The key the app trusts, as written in uupdate.pas
const embeddedKey = () => {
  const source = fs.readFileSync(path.join(Desktop, "src", "app", "uupdate.pas"), "utf8");
  const found = /PublisherKey\s*=\s*'([^']*)'/.exec(source);
  if (!found) fail("PublisherKey not found in src/app/uupdate.pas.");
  return found[1];
};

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
  fs.writeFileSync(p.manifest, text);
  fs.writeFileSync(p.signature, crypto.sign(null, Buffer.from(text), key).toString("base64") + "\n");
  console.log(`\n${p.setup}\n${manifest.size} bytes, sha256 ${manifest.sha256}\nSigned manifest: ${p.manifest}`);
  console.log(`Publish with: node tools/release.mjs publish ${version}`);
} else if (command === "publish") {
  checkVersion(version);
  const p = paths(version);
  for (const file of [p.setup, p.manifest, p.signature])
    if (!fs.existsSync(file)) fail(`${file} is missing: run "build ${version}" first.`);
  const manifest = JSON.parse(fs.readFileSync(p.manifest, "utf8"));
  const signature = Buffer.from(fs.readFileSync(p.signature, "utf8").trim(), "base64");
  if (!crypto.verify(null, fs.readFileSync(p.manifest), crypto.createPublicKey({
    key: Buffer.concat([Buffer.from("302a300506032b6570032100", "hex"), Buffer.from(embeddedKey(), "base64")]),
    format: "der", type: "spki",
  }), signature)) fail("The signature of latest.json does not match the key of the app.");
  run("gh", ["release", "create", `v${version}`, "--repo", Repo, "--title", `decisao.net ${version}`,
    "--notes", manifest.notes || `decisao.net ${version}`, "--latest", p.setup, p.manifest, p.signature]);
} else {
  fail("Usage: node tools/release.mjs keygen | pubkey | version <version> | current | build <version> [notes] | publish <version>");
}
