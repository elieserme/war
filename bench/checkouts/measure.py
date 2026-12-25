"""Local Native AOT comparison with four cashiers selling the same SKU."""
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal
from http.client import HTTPConnection
import json
import os
from pathlib import Path
from math import ceil
import secrets
from statistics import median
import subprocess
import sys
from threading import Barrier
from time import perf_counter
from urllib.parse import parse_qs, urlparse
from uuid import uuid7


class Operator:
    def __init__(self, port, owner=False):
        self.owner = owner
        self.http = HTTPConnection('127.0.0.1', port, timeout=60)
        self.headers = {'Content-Type': 'application/json'}
        self.count = 0

    def call(self, path, data=None, status=None, method=None):
        self.http.request(method or ('POST' if data is not None else 'GET'), path,
                          json.dumps(data) if data is not None else None, self.headers)
        response = self.http.getresponse()
        body = response.read()
        if response.status != (status or (201 if data is not None else 200)):
            raise RuntimeError(f'HTTP {response.status} on {path.split("/")[2]}')
        assert response.getheader('X-Request-Id') and response.getheader('X-Content-Type-Options') == 'nosniff'
        return json.loads(body) if body else None

    def open(self, auth, store, account):
        self.headers['Authorization'] = 'Bearer ' + auth['accessToken']
        self.session = self.call('/v1/cash-sessions/open', dict(storeId=store,
                                 financialAccountId=account, openingAmount=0))['id']

    def sell(self, template, replay=False):
        body = dict(template, id=str(uuid7()))
        result = self.call('/v1/sales-orders', body)
        if replay:
            # Discard the acknowledged response and resend the same operation.
            result = self.call('/v1/sales-orders', body, 200)
        assert result['id'] == body['id'] and result['status'] == 'completed'
        assert result['cashSessionId'] == self.session
        assert (Decimal(result['totalCost']) == 4 if self.owner else result.get('totalCost') is None)
        assert Decimal(result['total']) == Decimal(result['paidAmount']) == 10
        self.count += 1

    def verify(self):
        summary = self.call('/v1/cash-sessions/' + self.session + '/summary')
        assert Decimal(summary['cashSales']) == self.count * 10


def seed(name, port):
    owner = Operator(port, owner=True)
    password = secrets.token_hex(16) + 'Aa1!'
    auth = owner.call('/v1/auth/signup', dict(
        user=dict(name='Owner', email='owner@example.test', password=password, acceptTerms=True),
        company=dict(cnpj='12345678000195', legalName='Benchmark LTDA', tradeName='Benchmark', taxRegime='mei')))
    owner.headers['Authorization'] = 'Bearer ' + auth['accessToken']
    plan = next(p for p in owner.call('/v1/billing/plans') if p['code'] == 'profissional')
    owner.call('/v1/billing/subscription/plan', dict(planId=plan['id']), 200, 'PUT')
    store = owner.call('/v1/stores')[0]['id']
    cash = owner.call('/v1/payment-methods?kind=cash')[0]
    owner.open(auth, store, cash['financialAccountId'])
    role = next(r['id'] for r in owner.call('/v1/roles?size=100') if r['code'] == 'seller')
    operators = [owner]
    for i in range(3):
        address = f'operator{i}@example.test'
        owner.call('/v1/users/invitations', dict(email=address, roleIds=[role]))
        link = subprocess.check_output(['psql', '-XqAt', '-v', 'ON_ERROR_STOP=1', '-d', name,
            '-v', 'email=' + address], input="""select payload->>'link' from email_outbox
            where to_email = :'email' and template='invite' order by created_at desc limit 1;
            """, text=True).strip()
        token = parse_qs(urlparse(link).query).get('token', [link])[0]
        assert token
        operator = Operator(port)
        signed = operator.call('/v1/auth/invitations/' + token + '/accept',
                               dict(name='Seller', password=password), 200)
        operator.open(signed, store, cash['financialAccountId'])
        operators.append(operator)
    unit = owner.call('/v1/units?code=UN')[0]['id']
    product = owner.call('/v1/products', dict(sku='P1', name='Product', unitId=unit, salePrice=10))['id']
    warehouse = owner.call('/v1/warehouses?isDefault=true')[0]['id']
    owner.call('/v1/stock/adjustments', dict(warehouseId=warehouse, reason='initial',
               items=[dict(productId=product, quantity=1000, unitCost=4)]))
    template = dict(storeId=store, complete=True, items=[dict(productId=product, quantity=1)],
                    payments=[dict(paymentMethodId=cash['id'], amount=10)])
    for operator in operators:
        operator.sell(template, replay=True)
        operator.verify()
    return operators, template


def cpu_seconds(name):
    fields = Path(f'/proc/{pids[name]}/stat').read_text().rsplit(')', 1)[1].split()
    return (int(fields[11]) + int(fields[12])) / os.sysconf('SC_CLK_TCK')


def run(pool, name, group, case, trial, workers, count):
    operators, template = group
    start = []
    ready = Barrier(workers, action=lambda: start.append(perf_counter()))

    def exercise(op):
        if case == 'sale':
            op.verify()
        else:
            op.call(case)
        ready.wait(timeout=30)
        samples = []
        for _ in range(count):
            begin = perf_counter()
            if case == 'sale':
                op.sell(template)
            else:
                op.call(case)
            samples.append((perf_counter() - begin) * 1000)
        return samples, perf_counter()

    cpu = cpu_seconds(name)
    output = list(pool.map(exercise, operators[:workers]))
    cpu = cpu_seconds(name) - cpu
    samples = sorted(t for part, _ in output for t in part)
    elapsed = max(end for _, end in output) - start[0]
    if case == 'sale':
        for op in operators[:workers]:
            op.verify()
    if trial:
        print(json.dumps(dict(app=name, case=case, trial=trial, workers=workers,
              cpu=cpu, count=len(samples), rps=len(samples)/elapsed, p50=median(samples),
              p95=samples[ceil(len(samples)*.95)-1])), flush=True)


pids = dict(zip(('before', 'after'), sys.argv[3:], strict=True))
groups = {name: seed(name, int(port)) for name, port in zip(('before', 'after'), sys.argv[1:3], strict=True)}
with ThreadPoolExecutor(max_workers=4) as pool:
    for case, workers, count in [('/health/live', 4, 400), ('/v1/auth/me', 4, 150),
                                  ('/v1/products?size=20', 4, 150), ('sale', 1, 30), ('sale', 4, 15)]:
        for trial in range(5):
            for name in list(groups)[::(-1)**trial]:
                run(pool, name, groups[name], case, trial, workers, count if trial else 5)
for operators, template in groups.values():
    for operator in operators:
        operator.verify()
    assert sum(o.count for o in operators) == 389
