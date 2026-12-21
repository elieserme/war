import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { setTimeout as sleep } from 'node:timers/promises';

const children = [];
let stopping = false;
// Stop both local clients once, preserving the exit status that triggered shutdown.
function stop(code) {
  if (stopping) return;
  stopping = true;
  process.exitCode = code;
  for (const child of children) child.kill();
}
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => stop(0));
try {
  for (const [project, port] of [['frontend', 5174], ['admin', 5173]]) {
    const child = spawn(process.execPath, ['node_modules/vite/bin/vite.js', '--host', 'localhost',
      '--port', String(port), '--strictPort'], {
      cwd: fileURLToPath(new URL('../../' + project + '/', import.meta.url)),
      stdio: 'inherit',
      env: { ...process.env, API_TARGET: 'http://127.0.0.1:' + (process.env.API_PORT || 8080),
        VITE_API_URL: '/api/v1', VITE_PLATFORM_NEXT: 'true', VITE_BASE_URL: '/' },
    });
    children.push(child);
    child.on('error', () => stop(1));
    child.on('exit', () => stop(1));
  }
  if (process.argv.includes('--check')) {
    for (const port of [5174, 5173]) {
      for (let i = 0; i < 60; i++) {
        await sleep(500);
        if (stopping) throw new Error('Vite terminated');
        const url = 'http://localhost:' + port;
        if (await fetch(url).then(r => r.ok, () => false) &&
            await fetch(url + '/api/health/ready').then(r => r.ok && !r.headers.get('content-type')?.includes('html'), () => false)) break;
        if (i === 59) throw new Error('Check failed on ' + port);
      }
    }
    stop(0);
  }
} catch (error) {
  stop(1);
  throw error;
}
