"""
The payments of the delivery are kept, and the parts of a delivered order get an NF-e
(docs/11 §11.1): the share of the parts in the discount and the other expenses of the order, the
payments in proportion to the nota. Ported from the Go API's fiscal_order_nfe_test.go.
"""

from __future__ import annotations

from datetime import timedelta

from core.audit import now
from fiscal.documents import poll
from tests import test_fiscal
from tests.conftest import at, s
from tests.test_fiscal_nfe import buyer, fiscal_product, nfe_company
from tests.test_sales import method_id, open_cash
from tests.test_services import SO, act, labor, move_to, service_order

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake


def test_the_parts_of_a_delivered_order_get_an_nfe(api, fake):
    o = api.signup("Loja A")
    open_cash(api, o, "0")
    cable, work = fiscal_product(api, o, "CABO", "19.90", "85444200"), labor(api, o)
    customer = buyer(api, o, "SP")
    body = service_order(
        api, o, customer, [{"productId": cable, "quantity": "2"}, {"productId": work, "quantity": "1.5"}]
    )
    # 39.80 of parts and 120 of labor, 17 of discount and 5 of other expenses: 147.80
    body |= {"discountAmount": "17", "otherAmount": "5"}
    id_ = api.create(o, SO, body)
    move_to(api, o, id_, "in_progress", 200)
    act(api, o, id_, "complete", {"solution": "Troca do cabo"}).expect(200)
    issue = f"{SO}/{id_}/nfe"
    nfe_company(api, o)
    api.post(issue, {}, o).problem(409, "invalid_status")

    paid = [
        {"paymentMethodId": method_id(api, o, "pix"), "amount": "100", "authorizationCode": "E123"},
        {"paymentMethodId": method_id(api, o, "cash"), "amount": "47.80", "receivedAmount": "50"},
    ]
    delivered = act(api, o, id_, "deliver", {"payments": paid}).expect(200)
    assert len(at(delivered, "payments")) == 2
    assert s(delivered, "payments[0].paymentMethodKind") == "pix"
    assert s(delivered, "payments[0].amount") == "100.00"
    assert s(delivered, "payments[0].authorizationCode") == "E123"
    assert s(delivered, "payments[1].receivedAmount") == "50.00"
    listed = api.get(f"{SO}?q={s(delivered, 'code')}", o).expect(200)
    assert len(at(listed, "[0].payments")) == 2

    doc = api.post(issue, {}, o).expect(202)
    assert s(doc, "kind") == "nfe"
    assert s(doc, "sourceType") == "service_order"
    assert s(doc, "number") == "1"
    # 39.80 − 4.23 (17 less the 12.77 of the labor) + 1.25 (5 less 3.75)
    assert s(doc, "amount") == "36.82"
    nfe = fake.sent[-1]
    assert len(at(nfe, "infNFe.det")) == 1
    assert at(nfe, "infNFe.det[0].prod.cProd") == "CABO"
    assert at(nfe, "infNFe.det[0].prod.CFOP") == "5102"
    assert at(nfe, "infNFe.det[0].prod.uCom") == "UN"
    assert at(nfe, "infNFe.det[0].prod.vDesc") == 4.23
    assert at(nfe, "infNFe.det[0].prod.vOutro") == 1.25
    assert at(nfe, "infNFe.total.ICMSTot.vNF") == 36.82
    assert at(nfe, "infNFe.ide.indPres") == 1
    assert at(nfe, "infNFe.ide.idDest") == 1
    # The payments of the order in proportion: 100 and 47.80 of 147.80 on 36.82, no change
    assert at(nfe, "infNFe.pag") == {
        "detPag": [
            {"indPag": 0, "tPag": "17", "vPag": 24.91, "card": {"tpIntegra": 2, "cAut": "E123"}},
            {"indPag": 0, "tPag": "01", "vPag": 11.91},
        ]
    }
    assert "OS " + s(delivered, "code") in at(nfe, "infNFe.infAdic.infCpl")
    api.post(issue, {}, o).problem(409, "fiscal_document_exists")
    # The NFS-e of the labor still goes: one live nota of each kind
    nfse = {"nfse": {"enabled": True, "nationalCode": "14.01.01", "issRate": "2"}}
    api.put("/v1/fiscal/settings", nfse, o).expect(200)
    assert s(api.post(f"{SO}/{id_}/nfse", {}, o).expect(202), "kind") == "nfse"
    poll(now() + timedelta(minutes=1))
    assert s(api.get(f"/v1/fiscal-documents/{s(doc, 'id')}", o).expect(200), "status") == "authorized"

    # An order of labor only has no NF-e
    only = api.create(o, SO, service_order(api, o, customer, [{"productId": work, "quantity": "1"}]))
    move_to(api, o, only, "in_progress", 200)
    act(api, o, only, "complete", {"solution": "Feito"}).expect(200)
    act(api, o, only, "deliver", {"payments": [{"paymentMethodId": method_id(api, o, "pix"), "amount": "80"}]}).expect(
        200
    )
    api.post(f"{SO}/{only}/nfe", {}, o).problem(422, "fiscal_no_products")
    # Another company does not see the order
    api.post(issue, {}, api.signup("Loja B")).problem(404, "not_found")
