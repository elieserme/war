"""Measure local cash sales on a disposable Core instance with pg_stat_statements."""
import argparse
import json
import secrets
import statistics
import subprocess
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal
from http.client import HTTPConnection
from math import ceil
from time import perf_counter


def counters(port, database):
    sql = """
        select coalesce(sum(calls),0),
               coalesce(sum(calls) filter (where query like '%p.promo_starts_at%'),0),
               coalesce(sum(calls) filter (where query like '%controls_stock, cost_price, tracking%'),0),
               coalesce(sum(calls) filter (where query like 'insert into sales_order_item %'),0),
               coalesce(sum(calls) filter (where query like 'update sales_order_item set %'),0),
               coalesce(sum(calls) filter (where query like 'insert into stock_movement %'),0),
               coalesce(sum(calls) filter (where query like 'update stock_balance %'
                                           or query like 'update stock_balance' || chr(10) || '%'),0)
        from pg_stat_statements
        where dbid = (select oid from pg_database where datname = current_database())
          and userid = 'core_app'::regrole and toplevel
    """
    result = subprocess.check_output(["psql", "-XAt", "-h", "127.0.0.1", "-p", str(port),
                                      "-d", database, "-c", sql], text=True)
    return list(map(int, result.split("|")))


def prepare(port, pgport, database, registers, pool, shared_port=None):
    http = HTTPConnection("127.0.0.1", port, timeout=90)
    headers = {"Content-Type": "application/json"}

    connections = [(http, headers)]

    def call(path, operator=0, expected=None, **params):
        connection, auth = connections[operator]
        payload = json.dumps(params) if params else None
        start = perf_counter()
        connection.request("POST" if params else "GET", "/v1/" + path, payload, auth)
        response = connection.getresponse()
        body = response.read()
        elapsed = 1000 * (perf_counter() - start)
        if response.status != (expected or (201 if params else 200)):
            raise RuntimeError(f"{path.split('/')[0]}: HTTP {response.status}")
        return (json.loads(body) if body else None), elapsed

    def get(path):
        return call(path)[0]

    password = secrets.token_hex(16) + "Aa1!"
    signup, _ = call("auth/signup", user=dict(name="Benchmark", email="sales@example.test",
                     password=password, acceptTerms=True),
                     company=dict(cnpj="12345678000195", legalName="Benchmark LTDA", tradeName="Benchmark"))
    headers["Authorization"] = "Bearer " + signup["accessToken"]
    unit = get("units?code=UN")[0]["id"]
    store = get("stores")[0]["id"]
    warehouse = get("warehouses?isDefault=true")[0]["id"]
    cash = get("payment-methods?kind=cash")[0]
    for number in range(1, registers):
        role = next(r for r in get("roles?size=100") if r["code"] == "seller")
        email = f"operator{number}@example.test"
        call("users/invitations", email=email, roleIds=[role["id"]])
        sql = """select payload->>'link' from email_outbox
                 where to_email = :'email' and template = 'invite'
                 order by created_at desc limit 1"""
        link = subprocess.check_output(["psql", "-XAt", "-h", "127.0.0.1", "-p", str(pgport),
                                        "-d", database, "-v", f"email={email}"], input=sql, text=True).strip()
        token = link.split("token=")[-1]
        member, _ = call(f"auth/invitations/{token}/accept", expected=200,
                         name="Operator", password=secrets.token_hex(16) + "Aa1!")
        connections.append((HTTPConnection("127.0.0.1", port, timeout=90),
                            {**headers, "Authorization": "Bearer " + member["accessToken"]}))
    sessions = [call("cash-sessions/open", operator=i, storeId=store, openingAmount="0",
                     financialAccountId=cash["financialAccountId"])[0]["id"] for i in range(registers)]
    products = [call("products", sku=f"P{i:04}", name=f"Produto {i}", unitId=unit,
                     salePrice="10")[0]["id"] for i in range(500)]
    for start in range(0, 500, 100):
        call("stock/adjustments", warehouseId=warehouse, reason="initial",
             items=[dict(productId=p, quantity="1000", unitCost="4") for p in products[start:start+100]])

    if shared_port:
        other = {"Content-Type": "application/json"}
        connections.append((HTTPConnection("127.0.0.1", shared_port, timeout=90), other))
        login, _ = call("auth/signin", operator=1, expected=200, email="sales@example.test", password=password)
        other["Authorization"] = "Bearer " + login["accessToken"]

    ids = set()
    total = 0

    takings = dict.fromkeys(sessions, 0)

    def sell(size, offset=0, active=registers):
        nonlocal total
        items = [dict(productId=p, quantity="1") for p in products[:size]]

        def send(i):
            return call("sales-orders", operator=i + offset, storeId=store, complete=True, items=items,
                        payments=[dict(paymentMethodId=cash["id"], amount=str(size * 10))])

        start = perf_counter()
        results = list(pool.map(send, range(active))) if active > 1 else [send(0)]
        duration = 1000 * (perf_counter() - start)
        for (sale, _), session in zip(results, sessions):
            if sale["id"] in ids or sale["status"] != "completed" or sale["cashSessionId"] != session:
                raise ValueError("Unexpected sale")
            ids.add(sale["id"])
            total += size * 10
            takings[session] += size * 10
            # Sellers may not read costs. The owner and the SQL checks cover them.
            if (session == sessions[0] or sale.get("totalCost") is not None) and Decimal(sale["totalCost"]) != size * 4:
                raise ValueError("Cost mismatch")
        return [elapsed for _, elapsed in results], duration

    def verify():
        summary = get("dashboard/summary?period=7d")["sales"]["current"]
        if int(summary["count"]) != len(ids) or Decimal(summary["total"]) != total:
            raise ValueError("Sales mismatch")
        for session in sessions:
            if Decimal(get("cash-sessions/" + session + "/summary")["cashSales"]) != takings[session]:
                raise ValueError("Cash mismatch")
        balance = get("stock/balances?productId=" + products[0])[0]
        if Decimal(balance["available"]) != 1000 - len(ids):
            raise ValueError("Stock mismatch")
        return total

    return sell, verify, connections


def run(args, pool):
    servers = [(args.database, args.port)]
    if args.compare:
        servers.append((args.compare[0], int(args.compare[1])))
    if len(set(x[0] for x in servers)) != len(servers):
        raise ValueError("Use separate databases")
    sizes = args.size or (1, 10, 50, 100, 500)
    if (args.samples + 5) * args.registers * len(sizes) > 1000:
        raise ValueError("Not enough stock for this many samples")
    clients = {db: prepare(port, args.pgport, db, args.registers, pool) for db, port in servers}
    for size in sizes:
        for sell, _, _ in clients.values():
            for _ in range(5):
                sell(size)
        before = {db: counters(args.pgport, db) for db in clients}
        times = {db: [] for db in clients}
        durations = {db: 0 for db in clients}
        for i in range(args.samples):
            for db in (clients if i % 2 == 0 else reversed(clients)):
                elapsed, duration = clients[db][0](size)
                times[db].extend(elapsed)
                durations[db] += duration
        after = {db: counters(args.pgport, db) for db in clients}
        for db, samples in times.items():
            delta = [(end - start) / len(samples) for start, end in zip(before[db], after[db])]
            total = clients[db][1]()
            if not delta[1] or not delta[5] or not delta[6]:
                raise ValueError("Missing query in pg_stat_statements")
            print(json.dumps(dict(database=db, items=size, samples=len(samples), registers=args.registers,
                                  p50_ms=round(statistics.median(samples), 3),
                                  p95_ms=round(sorted(samples)[ceil(.95 * len(samples))-1], 3),
                                  sales_s=round(1000 * len(samples) / durations[db], 2),
                                  sql=delta[0], prices=delta[1], stock=delta[2],
                                  inserts=delta[3], updates=delta[4], total=total,
                                  movements=delta[5], balances=delta[6],
                                  ms=[round(t, 3) for t in samples])), flush=True)
    for _, _, connections in clients.values():
        for connection, _ in connections:
            connection.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--pgport", type=int, required=True)
    parser.add_argument("--database", required=True)
    parser.add_argument("--compare", nargs=2, metavar=("DATABASE", "PORT"))
    parser.add_argument("--size", action="append", type=int, choices=range(1, 501), metavar="N",
                        help="Measure this cart size (1 to 500 items), repeatable")
    parser.add_argument("--samples", type=int, default=20, choices=range(1, 196), metavar="N")
    parser.add_argument("--registers", type=int, default=1, choices=(1, 2))
    args = parser.parse_args()
    with ThreadPoolExecutor(max_workers=args.registers) as pool:
        run(args, pool)
