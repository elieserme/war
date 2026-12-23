"""Synthetic data for a disposable local Core database."""
import json
import secrets
from datetime import UTC, datetime, timedelta
from http.client import HTTPConnection
from zoneinfo import ZoneInfo


def seed(port):
    http = HTTPConnection("127.0.0.1", port, timeout=60)
    headers = {"Content-Type": "application/json"}

    def call(path, post=False, **data):
        http.request("POST" if post or data else "GET", "/v1/" + path,
                     json.dumps(data or None) if post or data else None, headers)
        response = http.getresponse()
        body = response.read()
        if response.status not in (200, 201):
            raise RuntimeError(f"{path}: HTTP {response.status}")
        return json.loads(body)

    def first(path):
        return call(path)[0]["id"]

    now = datetime.now(ZoneInfo("America/Sao_Paulo"))
    signup = call("auth/signup", user=dict(name="Benchmark", email="reports@example.test",
                  password=secrets.token_hex(16) + "Aa1!", acceptTerms=True),
                  company=dict(cnpj="12345678000195", legalName="Benchmark LTDA", tradeName="Benchmark"))
    token = signup["accessToken"]
    headers["Authorization"] = "Bearer " + token
    unit = first("units?code=UN")
    store = first("stores")
    warehouse = first("warehouses?isDefault=true")
    account = call("payment-methods?kind=cash")[0]["financialAccountId"]
    method = first("payment-methods?kind=pix")
    session = call("cash-sessions/open", storeId=store, openingAmount="100",
                   financialAccountId=account)["id"]
    category = first("financial-categories?code=2.05")
    customers = [call("partners", personType="individual", name=f"Cliente {i}")["id"]
                 for i in range(30)]
    products = [call("products", sku=f"P{i:04}", name=f"Produto {i}", unitId=unit,
                     salePrice="10", minStock="20" if i % 2 else "5")["id"]
                for i in range(120)]
    call("stock/adjustments", warehouseId=warehouse, reason="initial",
         items=[dict(productId=p, quantity="20", unitCost="4") for p in products])
    for day in reversed(range(365)):
        timestamp = now - timedelta(days=day)
        date = timestamp.date().isoformat()
        customer = customers[day % len(customers)]
        for i in range(2):
            product = products[(2 * day + i) % len(products)]
            call("sales-orders", storeId=store, complete=True, issueDate=date,
                 customerId=customer, offlineAt=timestamp.astimezone(UTC).isoformat(),
                 items=[dict(productId=product, quantity="1", commissionPercent="5")],
                 payments=[dict(paymentMethodId=method, amount="10")])
        call("financial-titles", kind="payable", description=f"Despesa {day}",
             categoryId=category, totalAmount="5", issueDate=date,
             installments=[dict(dueDate=date, amount="5")])
        if day % 3 == 0:
            call("service-orders", customerId=customer, storeId=store,
                 reportedIssue="Teste", offlineAt=timestamp.astimezone(UTC).isoformat(),
                 equipments=[dict(equipmentType="Celular", model="X10")], items=[])
    count = call("inventory-counts", warehouseId=warehouse, scope="full")["id"]
    call(f"inventory-counts/{count}/start", post=True)
    http.close()
    return token, now.date(), session, count
