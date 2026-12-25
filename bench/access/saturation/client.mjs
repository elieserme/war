import assert from 'node:assert/strict'
import { Agent, request } from 'node:http'
import { gunzipSync } from 'node:zlib'
import { parentPort, workerData } from 'node:worker_threads'

export const agent = new Agent({ keepAlive: true, maxFreeSockets: 64 })

export function send(port, path, token, body, expected = 200, onHeaders, method = body ? 'POST' : 'GET') {
    return new Promise((resolve, reject) => {
        const headers = { 'Accept-Encoding': 'gzip', 'Content-Type': 'application/json' }
        if (token) headers.Authorization = 'Bearer ' + token
        const req = request({ host: '127.0.0.1', port, path: '/v1/' + path,
            method, agent, headers }, res => {
            onHeaders?.(res.headers)
            const parts = []
            res.on('error', reject)
            res.on('data', chunk => parts.push(chunk))
            res.on('end', () => {
                if (res.statusCode !== expected) {
                    reject(new Error(path.split('/')[0] + ' returned ' + res.statusCode))
                    return
                }
                const data = Buffer.concat(parts)
                resolve(res.headers['content-encoding'] === 'gzip' ? gunzipSync(data) : data)
            })
        })
        req.setTimeout(15000, () => req.destroy(new Error('HTTP timeout')))
        req.on('error', reject)
        req.end(body ? JSON.stringify(body) : undefined)
    })
}

export async function runClients(clients, port, concurrency, duration, offset, stride, operation) {
    if (operation && operation !== 'mixed') {
        clients = clients.map(c => ({ ...c, samples: c.samples.filter(s => s.kind === operation) }))
        assert.ok(clients.every(c => c.samples.length > 0))
    }
    const counts = Array(clients.length).fill(0)
    const times = {}
    const catalog = clients[0].samples[0].kind !== undefined
    const groupSize = catalog && (!operation || operation === 'mixed') ? 4 : 1
    const start = performance.now()
    await Promise.all(Array.from({ length: concurrency / stride }, async (_, worker) => {
        let step = worker * stride + offset
        step *= groupSize
        while (performance.now() - start < duration) {
            const i = (catalog ? Math.floor(step / groupSize) : step) % clients.length
            const { token, samples } = clients[i]
            const index = catalog ? Math.floor(step / (groupSize * clients.length)) * groupSize + step % groupSize
                : Math.floor(step / clients.length) + i
            const { path, data, kind } = samples[index % samples.length]
            const samplesMs = times[kind ?? 'all'] ??= []
            const t = performance.now()
            const response = await send(port, path, token)
            samplesMs.push(performance.now() - t)
            assert.ok(response.equals(data), 'Unexpected response for ' + path.split('/')[0])
            counts[i]++
            step += catalog ? 1 : concurrency
        }
    }))
    return { counts, times }
}

if (parentPort) {
    parentPort.on('message', async ({ port, concurrency, duration, operation }) => {
        parentPort.postMessage(await runClients(workerData.clients, port, concurrency, duration,
            workerData.offset, workerData.stride, operation))
    })
}
