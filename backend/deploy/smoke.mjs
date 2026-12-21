// Disposable, empty CI project only. Creates a synthetic tenant.
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
const { API_PORT, COMPOSE_PROJECT_NAME, PLATFORM_ADMIN_EMAIL, PLATFORM_ADMIN_PASSWORD } = process.env;
assert.match(COMPOSE_PROJECT_NAME, /^war-verify-[0-9]+$/);
assert.match(API_PORT, /^\d{4,5}$/);
const base = 'http://127.0.0.1:' + API_PORT;
// Reject redirects and unexpected status codes so a proxy fallback cannot pass as a healthy API.
async function request(path, status, headers = {}, data) {
  const response = await fetch(base + path, {
    method: data ? 'POST' : 'GET', redirect: 'error',
    headers: { 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify(data), signal: AbortSignal.timeout(15000),
  });
  assert.equal(response.status, status, path + ' returned ' + response.status);
  return response;
}
for (const origin of ['http://localhost:5174', 'http://localhost:5173', 'https://other.invalid']) {
  const response = await request('/health/ready', 200, { Origin: origin });
  assert.equal(response.headers.get('access-control-allow-origin'), origin.endsWith('.invalid') ? null : origin);
}
const setup = await request('/v1/platform/auth/signin', 200, {}, {
  email: PLATFORM_ADMIN_EMAIL, password: PLATFORM_ADMIN_PASSWORD,
});
export const enrollment = await setup.json();
assert.equal(enrollment.step, 'setup');
const signup = await request('/v1/auth/signup', 201, {}, {
  company: { cnpj: '11222333000181', legalName: 'Demo', tradeName: 'Demo', taxRegime: 'mei' },
  user: { name: 'Demo', email: 'demo@example.invalid', password: randomUUID() + 'Aa1!', acceptTerms: true },
});
export const session = { Authorization: 'Bearer ' + (await signup.json()).accessToken };
await request('/v1/auth/me', 200, session);
console.log('Origins, platform MFA setup and tenant session verified.');
