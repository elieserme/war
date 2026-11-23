"""
The NF-e of a sale (docs/11 §5): the body for the SEFAZ, the number reserved and given again after a
rejection, the payments, the cancellation within 24 h, ported from the Go API's fiscal_nfe_test.go
"""

from __future__ import annotations

from datetime import timedelta

from core.audit import now
from fiscal.documents import poll
from fiscal.models import FiscalDocument
from tests import test_fiscal
from tests.conftest import at, s
from tests.test_fiscal import fiscal_company, upload
from tests.test_sales import method_id, open_cash, sale_body, stocked

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake

# The barcodes of the products of the tests (one is unique per company)
BARCODES = {"CABO": "7891000315507"}


def nfe_company(api, o) -> None:
    """A company ready for the NF-e: the registration, the certificate, the NF-e on"""
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    upload(api, o, "senha").expect(200)
    api.put("/v1/fiscal/settings", {"nfe": {"enabled": True, "additionalInfo": "Troca em 7 dias"}}, o).expect(200)


def fiscal_product(api, o, sku: str, price: str, ncm: str) -> str:
    """A product with 10 in stock and its NCM"""
    body = {"sku": sku, "name": "Produto " + sku, "unitId": api.unit_id(o, "UN"), "salePrice": price}
    body |= {"ncm": ncm, "cstCsosn": "102", "barcode": BARCODES.get(sku)}
    id_ = api.create(o, "/v1/products", body)
    warehouse = s(api.get("/v1/warehouses?isDefault=true", o).expect(200), "[0].id")
    items = [{"productId": id_, "quantity": "10", "unitCost": "4"}]
    api.post("/v1/stock/adjustments", {"warehouseId": warehouse, "reason": "initial", "items": items}, o).expect(201)
    return id_


def buyer(api, o, state: str) -> str:
    """A customer with CPF and address, in Rio de Janeiro or São Paulo"""
    city, ibge = ("Rio de Janeiro", "3304557") if state == "RJ" else ("São Paulo", "3550308")
    address = {"street": "Rua do Ouvidor", "number": "50", "district": "Centro", "city": city, "cityIbgeCode": ibge}
    address |= {"state": state, "zipCode": "20040030"}
    body = {"personType": "individual", "name": "Ana Lima", "document": "52998224725", "email": "ana@cliente.com.br"}
    return api.create(o, "/v1/partners", body | {"addresses": [address]})


def completed_sale(api, o, customer: str, product: str) -> str:
    """A sale of a product (2 × 19.90) and a service (30), 10 of freight, paid with pix (60) and
    cash (19.80, 30 given)"""
    service = {
        "sku": "INST",
        "name": "Instalação",
        "kind": "service",
        "unitId": api.unit_id(o, "HR"),
        "salePrice": "30",
    }
    service_id = api.create(o, "/v1/products", service)
    body = sale_body(api, o, [{"productId": product, "quantity": "2"}, {"productId": service_id, "quantity": "1"}])
    body |= {"customerId": customer, "freightAmount": "10", "complete": True}
    body["payments"] = [
        {"paymentMethodId": method_id(api, o, "pix"), "amount": "60.00"},
        {"paymentMethodId": method_id(api, o, "cash"), "amount": "19.80", "receivedAmount": "30"},
    ]
    return api.create(o, "/v1/sales-orders", body)


def test_an_nfe_is_issued_from_a_completed_sale(api, fake):
    o = api.signup("Loja A")
    open_cash(api, o, "0")
    product = fiscal_product(api, o, "CABO", "19.90", "85444200")
    sale = completed_sale(api, o, buyer(api, o, "RJ"), product)
    issue = f"/v1/sales-orders/{sale}/nfe"
    api.post(issue, {}, o).problem(422, "fiscal_not_ready")
    nfe_company(api, o)
    doc = api.post(issue, {}, o).expect(202)
    assert s(doc, "kind") == "nfe"
    assert s(doc, "status") == "pending"
    assert s(doc, "series") == "1"
    assert s(doc, "number") == "1"
    # The products and the freight: 39.80 + 10
    assert s(doc, "amount") == "49.80"
    doc_id = s(doc, "id")
    body = fake.sent[-1]
    assert body["referencia"] == doc_id
    assert at(body, "infNFe.ide.cUF") == 35
    assert at(body, "infNFe.ide.nNF") == 1
    assert at(body, "infNFe.ide.idDest") == 2
    assert at(body, "infNFe.ide.indFinal") == 1
    assert at(body, "infNFe.emit.CRT") == 1
    assert at(body, "infNFe.dest.CPF") == "52998224725"
    assert at(body, "infNFe.dest.xNome") == "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"
    assert at(body, "infNFe.dest.indIEDest") == 9
    assert at(body, "infNFe.dest.enderDest.UF") == "RJ"
    # The service is left out; the CFOP follows the other state
    assert len(at(body, "infNFe.det")) == 1
    assert at(body, "infNFe.det[0].prod.CFOP") == "6102"
    assert at(body, "infNFe.det[0].prod.NCM") == "85444200"
    assert at(body, "infNFe.det[0].prod.cEAN") == "7891000315507"
    assert at(body, "infNFe.det[0].prod.vFrete") == 10
    assert at(body, "infNFe.det[0].imposto.ICMS") == {"ICMSSN102": {"CSOSN": "102", "orig": 0}}
    assert at(body, "infNFe.total.ICMSTot.vNF") == 49.8
    assert at(body, "infNFe.transp.modFrete") == 0
    # The payments of a sale with a service go in proportion: 60 and 19.80 of 79.80 on 49.80
    assert at(body, "infNFe.pag.detPag") == [
        {"indPag": 0, "tPag": "17", "vPag": 37.44, "card": {"tpIntegra": 2}},
        {"indPag": 0, "tPag": "01", "vPag": 12.36},
    ]
    info = at(body, "infNFe.infAdic.infCpl")
    assert "SIMPLES NACIONAL" in info and "Troca em 7 dias" in info
    api.post(issue, {}, o).problem(409, "fiscal_document_exists")
    # The job: authorized with its key, the XML kept
    poll(now() + timedelta(minutes=1))
    authorized = api.get(f"/v1/fiscal-documents/{doc_id}", o).expect(200)
    assert s(authorized, "status") == "authorized"
    assert s(authorized, "accessKey") == "35261112345678000195550010000000011000000017"
    assert s(authorized, "messages[0].description") == "Autorizado o uso da NF-e"
    assert FiscalDocument.objects.get(id=doc_id).xml_path
    assert s(api.get(f"/v1/fiscal-documents/{doc_id}/pdf", o).expect(200), "fileName") == "nfe-1.pdf"
    # The cancellation: refused by the SEFAZ, then registered
    cancel = f"/v1/fiscal-documents/{doc_id}/cancel"
    api.post(cancel, {"reason": "Pode recusar este pedido"}, o).problem(422, "fiscal_rejected")
    assert s(api.post(cancel, {"reason": "Venda lançada em duplicidade"}, o).expect(200), "status") == "cancelling"
    assert s(api.post(f"/v1/fiscal-documents/{doc_id}/refresh", {}, o).expect(200), "status") == "cancelled"
    # The next NF-e takes the next number
    assert s(api.post(issue, {}, o).expect(202), "number") == "2"


def test_a_rejected_nfe_gives_its_number_again(api, fake):
    o = api.signup("Loja A")
    open_cash(api, o, "0")
    nfe_company(api, o)
    customer = buyer(api, o, "SP")
    # Without NCM the NF-e is not sent
    plain = stocked(api, o, "SEM", "10")
    body = sale_body(api, o, [{"productId": plain, "quantity": "1"}])
    body |= {"customerId": customer, "complete": True}
    body["payments"] = [{"paymentMethodId": method_id(api, o, "pix"), "amount": "10.00"}]
    api.post(f"/v1/sales-orders/{api.create(o, '/v1/sales-orders', body)}/nfe", {}, o).problem(422, "fiscal_products")
    # Without a customer, neither
    body["customerId"] = None
    sale = api.create(o, "/v1/sales-orders", body)
    api.post(f"/v1/sales-orders/{sale}/nfe", {}, o).problem(422, "fiscal_customer_required")
    # Rejected by the SEFAZ (an NCM it does not know): the number 1 is given again
    wrong = fiscal_product(api, o, "ERR", "10", "99999999")
    body |= {"customerId": customer, "items": [{"productId": wrong, "quantity": "1"}]}
    sale = api.create(o, "/v1/sales-orders", body)
    rejected = api.post(f"/v1/sales-orders/{sale}/nfe", {}, o).expect(202)
    assert s(rejected, "status") == "rejected"
    assert s(rejected, "number") == "1"
    assert s(rejected, "messages[0].code") == "778"
    good = fiscal_product(api, o, "BOM", "10", "85444200")
    body["items"] = [{"productId": good, "quantity": "1"}]
    other = api.create(o, "/v1/sales-orders", body)
    assert s(api.post(f"/v1/sales-orders/{other}/nfe", {}, o).expect(202), "number") == "1"
    # An open sale has no NF-e
    body["complete"] = False
    draft = api.create(o, "/v1/sales-orders", body)
    api.post(f"/v1/sales-orders/{draft}/nfe", {}, o).problem(409, "invalid_status")
    # The next new one takes 2
    body["complete"] = True
    again = api.create(o, "/v1/sales-orders", body)
    assert s(api.post(f"/v1/sales-orders/{again}/nfe", {}, o).expect(202), "number") == "2"
    assert len(api.get("/v1/fiscal-documents?kind=nfe&status=rejected", o).expect(200)) == 1
