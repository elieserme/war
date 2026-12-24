"""Local HTTP comparison of two isolated APIs on disposable databases."""
import argparse
import json
import secrets
import statistics
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal
from http.client import HTTPConnection
from math import ceil
from threading import Barrier
from time import perf_counter


def stats(label, path, times, seconds, lengths, **extra):
    samples = sorted(times)
    print(json.dumps(dict(api=label, case=path, n=len(times), seconds=round(seconds, 5),
                          rps=round(len(times) / seconds, 2),
                          p50=round(statistics.median(samples), 3),
                          p95=round(samples[ceil(.95 * len(times)) - 1], 3),
                          bytes=round(statistics.mean(lengths)), **extra)), flush=True)


class Client:
    def __init__(self, name, port, state=None):
        self.name, self.port = name, port
        self.http = HTTPConnection("127.0.0.1", port, timeout=90)
        self.headers = {"Content-Type": "application/json"}
        self.state = state or {}
        if state is None:
            signup = self.call("auth/signup", user=dict(name="Benchmark", email="bench@example.test",
                               password=secrets.token_hex(15) + "Aa1!", acceptTerms=True),
                               company=dict(cnpj="12345678000195", legalName="Benchmark LTDA",
                                            tradeName="Benchmark", taxRegime="mei"))
            self.state["token"] = signup["accessToken"]
        self.headers["Authorization"] = "Bearer " + self.state["token"]
        if state is None:
            self.prepare()
        self.ids = {self.state["sale"]}
        self.units = 1

    def call(self, path, **params):
        self.http.request("POST" if params else "GET", "/v1/" + path,
                          json.dumps(params) if params else None, self.headers)
        response = self.http.getresponse()
        body = response.read()
        if response.status != (201 if params else 200):
            raise RuntimeError(f"{self.name} {path.split('/')[0]} HTTP {response.status}")
        return json.loads(body)

    def prepare(self):
        get = self.call
        store = get("stores")[0]["id"]
        unit = get("units?code=UN")[0]["id"]
        wh = get("warehouses?isDefault=true")[0]["id"]
        cash = get("payment-methods?kind=cash")
        if cash:
            method = cash[0]
        else:
            account = get("financial-accounts", storeId=store, name="Caixa", kind="cash", openingBalance=0)
            method = get("payment-methods", name="Dinheiro", kind="cash",
                         financialAccountId=account["id"], allowsChange=True)
        session = get("cash-sessions/open", storeId=store, financialAccountId=method["financialAccountId"],
                      openingAmount=0)
        products = [get("products", sku=f"P{i:04}", name=f"Produto {i}", unitId=unit, salePrice=10)["id"]
                    for i in range(100)]
        get("stock/adjustments", warehouseId=wh, reason="initial",
            items=[dict(productId=p, quantity=1000, unitCost=4) for p in products])
        self.state.update(store=store, method=method["id"], wh=wh, products=products, session=session["id"])
        self.state["sale"] = get("sales-orders", **self.order(1))["id"]

    def order(self, n):
        return dict(storeId=self.state["store"], complete=True,
                    items=[dict(productId=p, quantity=1) for p in self.state["products"][:n]],
                    payments=[dict(paymentMethodId=self.state["method"], amount=10 * n)])

    def sell(self, payload, n):
        start = perf_counter()
        self.http.request("POST", "/v1/sales-orders", payload, self.headers)
        response = self.http.getresponse()
        body = response.read()
        ms = 1000 * (perf_counter() - start)
        if response.status != 201:
            raise RuntimeError(f"{self.name} sale HTTP {response.status}")
        sale = json.loads(body)
        if (sale["id"] in self.ids or sale["status"] != "completed" or len(sale["items"]) != n
                or Decimal(sale["totalCost"]) != n * 4 or Decimal(sale["total"]) != n * 10
                or Decimal(sale["paidAmount"]) != n * 10 or sale["cashSessionId"] != self.state["session"]):
            raise ValueError(f"{self.name} sale mismatch")
        self.ids.add(sale["id"])
        self.units += n
        return ms, len(body)

    def verify(self):
        summary = self.call("cash-sessions/" + self.state["session"] + "/summary")
        stock = self.call("stock/balances?productId=" + self.state["products"][0])[0]
        if Decimal(summary["cashSales"]) != self.units * 10 or Decimal(stock["available"]) != 1000 - len(self.ids):
            raise ValueError(f"{self.name} cash or stock mismatch")

    def paths(self):
        return {"auth/me": "auth/me", "products": "products?size=20",
                "product": "products/" + self.state["products"][0],
                "stock": "stock/balances?size=20", "sales": "sales-orders?size=20&sort=-number",
                "sale": "sales-orders/" + self.state["sale"], "titles": "financial-titles?size=20",
                "cash": "cash-sessions/" + self.state["session"] + "/summary"}


def expand_catalog(clients):
    for c in clients:
        unit = c.call("units?code=UN")[0]["id"]
        for start in range(100, 500, 100):
            products = [c.call("products", sku=f"P{i:04}", name=f"Produto {i}", unitId=unit, salePrice=10)["id"]
                        for i in range(start, start + 100)]
            c.call("stock/adjustments", warehouseId=c.state["wh"], reason="initial",
                   items=[dict(productId=p, quantity=1000, unitCost=4) for p in products])
            c.state["products"].extend(products)


def sales(clients, sizes):
    for c in clients:
        c.verify()
    for n in sizes:
        payloads = {c: json.dumps(c.order(n)) for c in clients}
        samples = {c: [] for c in clients}
        for i in range(25):
            for c in (clients if i % 2 == 0 else reversed(clients)):
                result = c.sell(payloads[c], n)
                if i >= 5:
                    samples[c].append(result)
        for c in clients:
            c.verify()
            times, lengths = zip(*samples[c])
            stats(c.name, f"post-{n}", times, sum(times) / 1000, lengths,
                  sales=len(c.ids), revenue=c.units * 10, ms=[round(t, 3) for t in times])


def reads(clients):
    workers = 4
    with ThreadPoolExecutor(max_workers=workers) as pool:
        for key in clients[0].paths():
            def load(client, duration):
                path = "/v1/" + client.paths()[key]
                start = [0.0]
                barrier = Barrier(workers, action=lambda: start.__setitem__(0, perf_counter()))

                def worker():
                    http = HTTPConnection("127.0.0.1", client.port, timeout=90)
                    times, lengths = [], []

                    def once():
                        t = perf_counter()
                        http.request("GET", path, headers=client.headers)
                        response = http.getresponse()
                        body = response.read()
                        elapsed = 1000 * (perf_counter() - t)
                        if response.status != 200 or not body:
                            raise RuntimeError(f"{client.name} {key} HTTP {response.status}")
                        return elapsed, len(body)

                    try:
                        once()
                        barrier.wait(timeout=30)
                        while perf_counter() - start[0] < duration:
                            ms, length = once()
                            times.append(ms)
                            lengths.append(length)
                        return times, lengths, perf_counter()
                    finally:
                        http.close()

                results = list(pool.map(lambda _: worker(), range(workers)))
                return ([ms for r in results for ms in r[0]], max(r[2] for r in results) - start[0],
                        [length for r in results for length in r[1]])

            for client in clients:
                data = client.call(client.paths()[key])
                if key in ("products", "stock", "sales", "titles") and len(data) != 20:
                    raise ValueError(f"Unexpected page for {key}")
                if key == "sales" and any(len(s["items"]) != 100 for s in data):
                    raise ValueError("Different sale sizes")
                load(client, 1)
            for i in range(4):
                for client in (clients if i % 2 == 0 else reversed(clients)):
                    stats(client.name, key, *load(client, 2), trial=i + 1)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--core", type=int, default=18367)
    parser.add_argument("--ef", type=int, default=18368)
    args = parser.parse_args()
    clients = [Client("core", args.core), Client("ef", args.ef)]
    sales(clients, (1, 10, 50, 100))
    reads(clients)
    expand_catalog(clients)
    sales(clients, (500,))
