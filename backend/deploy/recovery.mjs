// Synthetic data only. No production environment files, existing projects or remote endpoints.
import { spawnSync } from 'node:child_process';
import { createHmac, randomBytes, randomUUID } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const cwd = fileURLToPath(new URL('../', import.meta.url));
// Generate independent credentials for disposable projects without reusing the operator’s environment.
const hex = () => randomBytes(32).toString('hex');
const id = randomBytes(8).readBigUInt64BE().toString();
const signing = randomBytes(48).toString('base64');
const roles = ['decisao_api', 'decisao_billing', 'decisao_mail'];
const sourcePort = 18741;
const targetPort = 18742;

// Keep each cluster in a distinct Compose project so the restore cannot read the source volume.
function project(name, port) {
  const env = {
    ...process.env, COMPOSE_PROJECT_NAME: name, API_PORT: String(port),
    COMPOSE_PROFILES: '', API_IMAGE: 'decisao-backend:local',
    POSTGRES_PASSWORD: hex(), AUTH_SIGNING_KEY: signing, BILLING_ACTOR_ID: randomUUID(),
    WEB_ORIGIN: 'http://localhost:5174', ADMIN_ORIGIN: 'http://localhost:5173',
    TRUSTED_PROXY_IP: '',
  };
  const passwords = roles.map(role => role.toUpperCase() + '_PASSWORD');
  for (const key of passwords) env[key] = hex();
  // Pass project-specific settings to Compose and fail the rehearsal on an unsuccessful command.
  function dc(args, input, extra = {}) {
    const result = spawnSync('docker', ['compose', '--env-file', '.env.example', '-p', name,
      '-f', 'docker-compose.prod.yml', '-f', 'docker-compose.local.yml', ...args],
      { cwd, input, env: { ...env, ...extra }, maxBuffer: 64 * 1024 * 1024, timeout: 240000 });
    if (result.status !== 0) {
      // Do not echo SQL, key material, variables or credentials from subprocess output.
      throw new Error(name + ' failed at ' + args.slice(0, 4).join(' ') + ' (' +
        (result.error?.code || result.status) + ')');
    }
    return result.stdout;
  }
  // Run PostgreSQL tools inside the database container with binary-safe standard input.
  const db = (args, input) => dc(['exec', '-T', 'db', ...args], input);
  // Restore login identities separately because a database dump does not include cluster roles.
  function createRoles() {
    const sql = roles.map((role, i) =>
      '\\getenv password ' + passwords[i] + '\nCREATE ROLE ' + role +
      " LOGIN NOBYPASSRLS PASSWORD :'password';").join('\n');
    dc(['exec', '-T', ...passwords.flatMap(key => ['-e', key]), 'db',
      'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-U', 'postgres', '-d', 'decisao'], sql + '\n');
  }
  // Compare business counts, pending mail and effective privileges across the two clusters.
  function snapshot() {
    return db(['psql', '-X', '-U', 'postgres', '-d', 'decisao', '-Atc', `
      SELECT (SELECT count(*) FROM organization.company),
             (SELECT count(*) FROM audit.revision),
             (SELECT count(*) FROM identity.mail_outbox WHERE sent_at IS NULL),
             (SELECT string_agg(rolname, ',' ORDER BY rolname) FROM pg_roles
              WHERE rolname LIKE 'decisao_%' AND (rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb)),
             (SELECT string_agg(rolname, ',' ORDER BY rolname) FROM pg_roles
              WHERE rolname LIKE 'decisao_%' AND has_function_privilege(rolname,'saas.monthly_due()', 'EXECUTE'))`])
      .toString().trim();
  }
  return { dc, db, createRoles, snapshot };
}

// RFC 6238, six digits, 30-second period as used by the platform authenticator.
// Recreate the synthetic operator’s authenticator code to test enrollment after recovery.
function currentCode(secret) {
  const bits = [...secret].map(c => {
    const index = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(c);
    assert.ok(index >= 0);
    return index.toString(2).padStart(5, '0');
  }).join('');
  const key = Buffer.from(bits.match(/.{8}/g).map(byte => parseInt(byte, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const hash = createHmac('sha1', key).update(counter).digest();
  return String((hash.readUInt32BE(hash.at(-1) & 15) & 0x7fffffff) % 1000000).padStart(6, '0');
}

const name = 'war-verify-' + id;
const source = project(name, sourcePort);
const target = project('war-recovery-' + id, targetPort);
const up = ['up', '-d', '--no-build', '--wait', '--wait-timeout', '150'];
const down = ['--profile', 'billing', 'down', '--volumes'];
const admin = { PLATFORM_ADMIN_NAME: 'Test Admin', PLATFORM_ADMIN_EMAIL: 'admin@example.invalid',
  PLATFORM_ADMIN_PASSWORD: hex().slice(0, 48) + 'Aa1!' };
try {
  source.dc(['--profile', 'mail', '--profile', 'billing', 'config', '--quiet']);
  source.dc(['--profile', 'billing', ...up]);
  source.dc(['run', '--rm', '--no-deps', 'migrate']);
  source.dc(['run', '--rm', '--no-deps', ...Object.keys(admin).flatMap(k => ['-e', k]),
    'api', 'platform-admin-create'], undefined, admin);
  Object.assign(process.env, admin, { API_PORT: String(sourcePort), COMPOSE_PROJECT_NAME: name });
  const { enrollment, session } = await import('./smoke.mjs');
  delete process.env.PLATFORM_ADMIN_PASSWORD;
  const clients = spawnSync(process.execPath, ['deploy/clients.mjs', '--check'], { cwd, stdio: 'inherit' });
  assert.equal(clients.status, 0);
  source.dc(['--profile', 'billing', 'stop', 'billing']);
  const before = source.snapshot();
  assert.match(before, /^1\|[1-9]\d*\|[1-9]\d*\|\|decisao_billing$/);
  const keyArchive = ['tar', '--sort=name', '--mtime=@0', '-C', '/keys', '-cf', '-', 'auth', 'mail', 'fiscal'];
  const keys = source.dc(['exec', '-T', 'api', ...keyArchive]);
  source.dc(['stop', 'api']);
  const dump = source.db(['pg_dump', '-U', 'postgres', '-Fc', 'decisao']);
  source.dc(['stop', 'db']);
  const start = performance.now();
  target.dc([...up, 'db']);
  target.createRoles();
  target.db(['pg_restore', '-U', 'postgres', '-d', 'decisao', '--exit-on-error', '--single-transaction'], dump);
  target.dc(['run', '--rm', '--no-deps', '-T', '--entrypoint', 'tar', 'api', '-C', '/keys', '-xf', '-'], keys);
  const restoredKeys = target.dc(['run', '--rm', '--no-deps', '-T', '--entrypoint', 'tar', 'api', ...keyArchive.slice(1)]);
  assert.ok(keys.equals(restoredKeys), 'Key volumes differ after restoration');
  target.dc(up);
  assert.equal(target.snapshot(), before);
  const url = 'http://127.0.0.1:' + targetPort + '/v1/';
  const options = { redirect: 'error', signal: AbortSignal.timeout(15000) };
  const me = await fetch(url + 'auth/me', { ...options, headers: session });
  assert.equal(me.status, 200);
  const verified = await fetch(url + 'platform/auth/verify', { ...options, method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ challenge: enrollment.challenge, code: currentCode(enrollment.secret) }) });
  assert.equal(verified.status, 200);
  assert.ok((await verified.json()).accessToken);
  console.log('Fresh cluster, grants, counts, session and MFA verified in ' +
    Math.round((performance.now() - start) / 1000) + 's after source shutdown.');
} finally {
  try { target.dc(down); } finally { source.dc(down); }
}
