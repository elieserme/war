"""
The national service list (docs/11 §11.2): searched by the code or the words, the code of a service
checked in it, kept on the item of the order and sent in the NFS-e. Ported from the Go API's
fiscal_service_codes_test.go.
"""

from __future__ import annotations

from tests import test_fiscal
from tests.conftest import at, s
from tests.test_fiscal import fiscal_company
from tests.test_fiscal_documents import nfse_company
from tests.test_fiscal_nfe import buyer
from tests.test_services import SO, act, move_to, part, service_order

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake


def test_the_service_codes_come_from_the_national_list(api, fake):
    o = api.signup("Loja A")
    api.get("/v1/utils/service-codes", None).expect(401)
    first = api.get("/v1/utils/service-codes", o).expect(200)
    assert len(first) == 20
    assert s(first, "[0].code") == "010101"
    assert s(first, "[0].item") == "Serviços de Informática e congêneres"
    codes = [c["code"] for c in api.get("/v1/utils/service-codes?q=14.0", o).expect(200)]
    assert codes == ["140101", "140201", "140301", "140401", "140501", "140601", "140701", "140801", "140901"]
    found = api.get("/v1/utils/service-codes?q=assistencia+tecnica", o).expect(200)
    assert found and s(found, "[0].code") == "140201"
    assert s(api.get("/v1/utils/service-codes/14.02.01", o).expect(200), "description") == "Assistência técnica."
    api.get("/v1/utils/service-codes/999999", o).problem(404, "not_found")

    # The service: a code of the list, kept with 6 digits
    service = {
        "sku": "AT",
        "name": "Assistência técnica",
        "kind": "service",
        "unitId": api.unit_id(o, "HR"),
        "salePrice": "80",
        "serviceCode": "123456",
    }
    api.post("/v1/products", service, o).invalid("serviceCode")
    service["serviceCode"] = "14.02.01"
    product = api.post("/v1/products", service, o).expect(201)
    assert s(product, "serviceCode") == "140201"
    work = s(product, "id")
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    api.put("/v1/fiscal/settings", {"nfse": {"nationalCode": "123456"}}, o).invalid("nfse.nationalCode")

    # The order keeps the code of the service when the item is saved
    nfse_company(api, o)
    items = [{"productId": part(api, o), "quantity": "1"}, {"productId": work, "quantity": "1"}]
    id_ = api.create(o, SO, service_order(api, o, buyer(api, o, "SP"), items))
    order = api.get(f"{SO}/{id_}", o).expect(200)
    assert at(order, "items[0].serviceCode") is None
    assert s(order, "items[1].serviceCode") == "140201"
    service["serviceCode"] = "14.01.01"
    api.put(f"/v1/products/{work}", service, o).expect(204)
    assert s(api.get(f"{SO}/{id_}", o).expect(200), "items[1].serviceCode") == "140201"
    move_to(api, o, id_, "in_progress", 200)
    act(api, o, id_, "complete", {"solution": "Feito"}).expect(200)
    api.post(f"{SO}/{id_}/nfse", {}, o).expect(202)
    assert at(fake.sent[-1], "infDPS.serv.cServ.cTribNac") == "140201"
