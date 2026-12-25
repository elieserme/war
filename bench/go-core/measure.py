"""Seed two disposable databases through HTTP and run alternating pairs."""
from decimal import Decimal
from http.client import HTTPConnection
from pathlib import Path
import json
import secrets
import statistics
import subprocess
import sys
import time

CASES = ('products,search,product,categories,partners,cash,chart,service-orders,'
         'sales,titles,dashboard,reports,signin')
EMAIL = 'bench@example.test'
PASSWORD = secrets.token_hex(15) + 'Aa1!'


class Client:
    def __init__(self, name, port, pid):
        self.name, self.port, self.pid = name, port, pid
        self.http = HTTPConnection('127.0.0.1', int(port), timeout=60)
        self.headers = {'Content-Type': 'application/json'}
        self.ids = set()
        signup = self.call('auth/signup',
                           user=dict(name='Benchmark', email=EMAIL, password=PASSWORD, acceptTerms=True),
                           company=dict(cnpj='12345678000195', legalName='Benchmark LTDA',
                                        tradeName='Benchmark', taxRegime='mei'))
        self.headers['Authorization'] = 'Bearer ' + signup['accessToken']
        self.store = self.call('stores')[0]['id']
        unit = self.call('units?code=UN')[0]['id']
        warehouse = self.call('warehouses?isDefault=true')[0]['id']
        cash = self.call('payment-methods?kind=cash')[0]
        self.method = cash['id']
        self.session = self.call('cash-sessions/open', storeId=self.store,
                                 financialAccountId=cash['financialAccountId'], openingAmount=0)['id']
        categories = [self.call('product-categories', name=f'Grupo {i}')['id'] for i in range(20)]
        for i in range(40):
            customer = self.call('partners', personType='individual', name=f'Cliente {i}')['id']
            self.call('service-orders', customerId=customer, storeId=self.store, reportedIssue='Teste',
                      equipments=[dict(equipmentType='Celular', model='X10')], items=[])
        self.products = [self.call('products', sku=f'P{i:04}', name=f'Produto {i}', unitId=unit,
                                   categoryId=categories[i % 20], salePrice=10)['id'] for i in range(100)]
        self.call('stock/adjustments', warehouseId=warehouse, reason='initial',
                  items=[dict(productId=p, quantity=100, unitCost=4) for p in self.products])
        for _ in range(100):
            self.sale()
        for route, count in {'products': 100, 'partners': 40, 'service-orders': 40,
                             'product-categories': 20, 'cash-sessions': 1, 'financial-titles': 100,
                             'sales-orders': 100}.items():
            assert len(self.call(route + '?size=100')) == count, route
        self.verify()
        subprocess.run(['psql', '-Xq', '-d', name, '-c', 'VACUUM ANALYZE'], check=True)

    def call(self, path, **params):
        self.http.request('POST' if params else 'GET', '/v1/' + path,
                          json.dumps(params) if params else None, self.headers)
        response = self.http.getresponse()
        body = response.read()
        if response.status != (201 if params else 200):
            raise ValueError(self.name, path.split('/')[0], response.status)
        return json.loads(body)

    def sale(self):
        result = self.call('sales-orders', storeId=self.store, complete=True,
                           items=[dict(productId=self.products[len(self.ids) % 100], quantity=2)],
                           payments=[dict(paymentMethodId=self.method, amount=20)])
        assert result['id'] not in self.ids and result['status'] == 'completed'
        assert Decimal(result['total']) == Decimal(result['paidAmount']) == 20
        assert result['cashSessionId'] == self.session
        self.ids.add(result['id'])

    def verify(self):
        cash = self.call('cash-sessions/' + self.session + '/summary')
        self.call('dashboard/summary')
        assert Decimal(cash['cashSales']) == len(self.ids) * 20
        print(self.name, len(self.ids), cash['cashSales'])


def measure_reads(client, load, out, number, catalog=False):
    cases = "products,search,product,categories" if catalog else CASES
    path = out / (client.name + '.jsonl')
    args = [load, '-url', f'http://127.0.0.1:{client.port}', '-pid', client.pid, '-email', EMAIL,
            '-password', PASSWORD, '-c', '8', '-time', '6s' if catalog else '2s', '-endpoints', cases, '-out', path]
    if subprocess.run(args).returncode:
        raise RuntimeError('load2 failed')
    rows = list(map(json.loads, path.read_text().splitlines()))
    assert [r['endpoint'] for r in rows] == cases.split(',') * number
    assert all(r['requests'] > 0 and r['statuses'] == {'200': r['requests']} for r in rows)


def measure_writes(client, out, number):
    times = []
    start = time.perf_counter()
    for _ in range(50):
        then = time.perf_counter()
        client.sale()
        times.append((time.perf_counter() - then) * 1000)
    elapsed = time.perf_counter() - start
    client.verify()
    row = dict(app=client.name, round=number, requests=50, seconds=elapsed, req_per_sec=50 / elapsed,
               p50_ms=statistics.median(times), p95_ms=sorted(times)[47], statuses={'201': 50},
               sales_after=len(client.ids), ms=[round(x, 4) for x in times])
    with (out / 'writes.jsonl').open('a') as stream:
        print(json.dumps(row), file=stream)


if __name__ == '__main__':
    phase, reference, load, output, port_a, port_b, pid_a, pid_b = sys.argv[1:]
    assert phase in ('reads', 'writes', 'catalog') and reference in ('go', 'previous')
    clients = [Client(reference, port_a, pid_a), Client('core', port_b, pid_b)]
    if phase == 'writes':
        for client in clients:
            for _ in range(10):
                client.sale()
    for i in range(4):
        for client in clients[::(-1) ** i]:
            if phase != 'writes':
                measure_reads(client, load, Path(output), i + 1, phase == "catalog")
            else:
                measure_writes(client, Path(output), i + 1)
