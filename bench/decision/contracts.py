"""Check the original binaries against audited client paths and a cross-process account block."""
import json
from pathlib import Path
import re
import subprocess
import sys
from time import sleep

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'go-core'))
from measure import Client
sys.path.insert(0, str(Path('core/tests').resolve()))
from test_client_routes import REQUEST, normalize


def request(c, path):
    c.http.request('GET', path, headers=c.headers)
    response = c.http.getresponse()
    return response.status, response.read()


def inspect(c):
    status, raw = request(c, '/openapi/v1.json')
    assert status == 200
    routes = {(method.upper(), normalize(path)) for path, record in json.loads(raw)['paths'].items()
              if path.startswith('/v1/') for method in record if method in ['get','post','put','delete','patch','head','options']}
    audited = set()
    for matrix in Path('core').glob('AUDITORIA-*.md'):
        for method, path in REQUEST.findall(matrix.read_text()):
            path = re.sub(r'^E(?=/|$)', '/fiscal/establishments/{storeId}', path)
            audited.add((method, normalize('/v1' + path)))
    assert len(audited) >= 313
    return dict(app=c.name, documented=len(routes), audited=len(audited), missing=sorted(audited-routes))


phase, ref, load, folder, a, b, pid_a, pid_b = sys.argv[1:]
assert ref == 'go' and phase == 'reads'
clients = [Client('go', a, pid_a), Client('core', b, pid_b)]
results = [inspect(c) for c in clients]
for c, r in zip(clients, results):
    path = '/v1/products/' + c.products[0]
    assert request(c, path)[0] == 200
    sql = "update public.custom_user set blocked_at=now() where email='bench@example.test' returning 1"
    assert subprocess.check_output(['psql', '-XqAt', '-v', 'ON_ERROR_STOP=1', '-d', c.name, '-c', sql],
                                   text=True).strip() == '1'
    r['immediate'] = request(c, path)[0]
    print(r)
sleep(62)
for c, r in zip(clients, results):
    c.http.close()
    r['after_62s'] = request(c, '/v1/products/' + c.products[0])[0]
Path(folder, 'contracts.json').write_text(json.dumps(results, indent=2)+'\n')
