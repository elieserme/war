import { randomBytes, randomUUID } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';

const mode = process.argv[2];
if (!['local', 'prod'].includes(mode)) throw new Error('Usage: node deploy/init-env.mjs local|prod');
const template = readFileSync(new URL('../.env.example', import.meta.url), 'utf8');
const values = {
  POSTGRES_PASSWORD: randomBytes(32).toString('hex'),
  DECISAO_API_PASSWORD: randomBytes(32).toString('hex'),
  DECISAO_BILLING_PASSWORD: randomBytes(32).toString('hex'),
  DECISAO_MAIL_PASSWORD: randomBytes(32).toString('hex'),
  AUTH_SIGNING_KEY: randomBytes(48).toString('base64'),
  BILLING_ACTOR_ID: randomUUID(),
  ...(mode === 'prod' ? {
    COMPOSE_PROJECT_NAME: 'decisao-erp-prod',
    API_IMAGE: '',
    WEB_ORIGIN: '',
    ADMIN_ORIGIN: '',
  } : {}),
};
// Replace only known template keys so new deployment options keep their documented defaults.
const content = template.replace(/^([A-Z_]+)=.*$/gm, (line, key) =>
  Object.hasOwn(values, key) ? key + '=' + values[key] : line);
writeFileSync(new URL('../.env.' + mode, import.meta.url), content, { mode: 0o600, flag: 'wx' });
console.log('Created .env.' + mode + '. Keep this file private.');
