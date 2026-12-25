import assert from 'node:assert/strict'
import { send } from '../../access/saturation/client.mjs'

export async function measure({ previous, current, reverse, paths, token, activate, sql, metrics, balanced }) {
    assert.equal(sql('show pg_stat_statements.track_planning'), 'on')
    // Colors already use scoped batches in both binaries. Keep their policy unchanged.
    paths.set('colors', await send(previous, 'colors', token))
    const stats = () => JSON.parse(sql(`
        select json_build_object(
            'calls', sum(calls), 'plans', sum(plans),
            'plan', sum(total_plan_time), 'exec', sum(total_exec_time),
            'scopeCalls', coalesce(sum(calls) filter (where query like '%set_config(%'), 0),
            'scopeExec', coalesce(sum(total_exec_time) filter (where query like '%set_config(%'), 0))
        from pg_stat_statements
        where userid = 'core_app'::regrole
          and dbid = (select oid from pg_database where datname = current_database())`))

    async function snapshot(port) {
        const addr = metrics.get(port)
        assert.match(addr, /^127\.0\.0\.1:\d+$/)
        const response = await fetch('http://' + addr + '/metrics')
        assert.ok(response.ok)
        const text = await response.text()
        const total = suffix => text.split('\n')
            .filter(line => line.startsWith('http_request_duration_seconds_' + suffix + '{'))
            .reduce((sum, line) => sum + Number(line.split(' ').at(-1)), 0)
        return { count: total('count'), milliseconds: 1000 * total('sum') }
    }

    async function block(round, mode) {
        const port = mode === 'previous' ? previous : current
        for (const [path, expected] of paths) {
            const route = path === 'colors' ? 'control' : path.startsWith('sync/') ? 'sync'
                : path.split('/')[0] + (path.includes('/') ? '/detail' : '/list')
            for (let i = 0; i < 12; i++) assert.ok((await send(port, path, token)).equals(expected), route)
            sql('select pg_stat_statements_reset()')
            const before = balanced && await snapshot(port)
            const samples = []
            for (let i = 0; i < 50; i++) {
                const start = performance.now()
                const body = await send(port, path, token)
                samples.push(+(performance.now() - start).toFixed(4))
                assert.ok(body.equals(expected), route)
            }
            const db = stats()
            assert.ok(db.calls >= samples.length)
            let apiMs
            if (balanced) {
                const after = await snapshot(port)
                assert.equal(after.count - before.count, samples.length)
                apiMs = +(after.milliseconds - before.milliseconds).toFixed(4)
            }
            console.log(JSON.stringify({ reverse, round, mode, route, samples, db, apiMs }))
        }
    }
    // Switch only between blocks. Never send a protected request to the previous API.
    for (let round = 0; round < 4; round++) {
        const enabledFirst = (round % 2 === 0) === reverse
        if (enabledFirst) {
            activate(true)
            await block(round, 'enabled')
            activate(false)
        }
        const pair = round < 2 ? ['previous', 'ready'] : ['ready', 'previous']
        for (const mode of pair) await block(round, mode)
        if (!enabledFirst) {
            activate(true)
            await block(round, 'enabled')
            activate(false)
        }
    }
}
