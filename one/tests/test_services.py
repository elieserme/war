"""Service orders: the states, their stock and money (docs/04 §9, §11.4), from
e2e/service_orders_test.go"""

import base64

from tests.conftest import all_of, at, file_form, find, png_image, s
from tests.test_finance import category
from tests.test_sales import available, method_id
from tests.test_stock import balance

SO = "/v1/service-orders"


def part(api, owner) -> str:
    """A part with 5 in stock at cost 20, sold for 50"""
    body = {"sku": "TELA", "name": "Tela", "unitId": api.unit_id(owner, "UN"), "salePrice": "50"}
    id_ = api.create(owner, "/v1/products", body)
    warehouse = s(api.get("/v1/warehouses?isDefault=true", owner).expect(200), "[0].id")
    adjustment = {
        "warehouseId": warehouse,
        "reason": "initial",
        "items": [{"productId": id_, "quantity": "5", "unitCost": "20"}],
    }
    api.post("/v1/stock/adjustments", adjustment, owner).expect(201)
    return id_


def labor(api, owner) -> str:
    body = {
        "sku": "MAO",
        "name": "Mão de obra",
        "kind": "service",
        "unitId": api.unit_id(owner, "HR"),
        "salePrice": "80",
    }
    return api.create(owner, "/v1/products", body)


def customer(api, owner) -> str:
    return api.create(owner, "/v1/partners", {"personType": "individual", "name": "Carlos", "phone": "11999990000"})


def service_order(api, session, customer_id: str, items: list) -> dict:
    return {
        "customerId": customer_id,
        "storeId": api.store(session),
        "reportedIssue": "Não liga",
        "equipments": [{"equipmentType": "Celular", "model": "X10", "serialNumber": "SN-123", "passwordHint": "1234"}],
        "items": items,
    }


def move_to(api, session, id_: str, to: str, expected: int) -> None:
    api.post(f"{SO}/{id_}/status", {"status": to}, session).expect(expected)


def act(api, session, id_: str, action: str, body):
    return api.post(f"{SO}/{id_}/{action}", body, session)


def partner_summary(api, owner, partner: str):
    return api.get(f"/v1/partners/{partner}/summary", owner).expect(200)


def test_an_order_goes_from_open_to_delivered(api):
    o = api.signup("Loja A")
    p = part(api, o)
    c = customer(api, o)
    items = [{"productId": p, "quantity": "1"}, {"productId": labor(api, o), "quantity": "1.5"}]
    id_ = api.create(o, SO, service_order(api, o, c, items))
    order = api.get(f"{SO}/{id_}", o).expect(200)
    assert s(order, "code") == "OS-000001"
    assert s(order, "status") == "open"
    assert s(order, "contactName") == "Carlos"
    assert all_of(at(order, "items"), "kind") == ["product", "service"]
    assert s(order, "subtotalProducts") == "50.00"
    assert s(order, "subtotalServices") == "120.00"
    assert s(order, "total") == "170.00"
    assert all_of(at(order, "history"), "toStatus") == ["open"]
    move_to(api, o, id_, "diagnosing", 200)
    move_to(api, o, id_, "awaiting_approval", 200)
    # approved only by the customer's answer
    move_to(api, o, id_, "in_progress", 409)
    answer = {"approved": True, "approvedByName": "Carlos", "channel": "whatsapp"}
    approved = act(api, o, id_, "approval", answer).expect(200)
    assert s(approved, "status") == "approved"
    assert s(approved, "approvalStatus") == "approved"
    # At work, the part is reserved; completed, it leaves the stock
    move_to(api, o, id_, "in_progress", 200)
    assert available(api, o, p) == "4.0000"
    act(api, o, id_, "complete", {}).invalid("solution")
    completed = act(api, o, id_, "complete", {"solution": "Troca da tela", "warrantyDays": 30}).expect(200)
    assert s(completed, "status") == "completed"
    assert isinstance(at(completed, "warrantyUntil"), str)
    assert s(completed, "items[0].stockApplied") == "true"
    assert s(completed, "items[0].unitCost") == "20.0000"
    stock = balance(api, o, "productId=" + p)
    assert s(stock, "[0].quantity") == "4.0000"
    assert s(stock, "[0].reserved") == "0.0000"
    # Delivered with the payments covering the total; services weigh more
    pix = method_id(api, o, "pix")
    act(api, o, id_, "deliver", {"payments": [{"paymentMethodId": pix, "amount": "100"}]}).expect(422)
    delivered = act(api, o, id_, "deliver", {"payments": [{"paymentMethodId": pix, "amount": "170"}]}).expect(200)
    assert s(delivered, "status") == "delivered"
    assert s(delivered, "paidAmount") == "170.00"
    everything = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed", "delivered"]
    assert all_of(at(delivered, "history"), "toStatus") == everything
    titles = api.get("/v1/financial-titles?sourceType=service_order", o).expect(200)
    assert s(titles, "[0].categoryId") == category(api, o, "1.02")
    assert s(titles, "[0].status") == "paid"
    move_to(api, o, id_, "in_progress", 409)
    summary = partner_summary(api, o, c)
    assert s(summary, "openServiceOrders") == "0"
    assert s(summary, "openReceivable") == "0.00"
    # In a list too, each order with its own history (read for the whole page at once)
    other = api.create(o, SO, service_order(api, o, c, [{"productId": p, "quantity": "1"}]))
    histories = {s(each, "id"): all_of(at(each, "history"), "toStatus") for each in api.get(SO, o).expect(200)}
    assert histories[id_] == everything
    assert histories[other] == ["open"]


def test_a_rejected_quote_is_completed_with_the_diagnosis(api):
    o = api.signup("Loja A")
    id_ = api.create(o, SO, service_order(api, o, customer(api, o), []))
    move_to(api, o, id_, "diagnosing", 200)
    move_to(api, o, id_, "awaiting_approval", 200)
    rejected = act(api, o, id_, "approval", {"approved": False}).expect(200)
    assert s(rejected, "status") == "awaiting_approval"
    assert s(rejected, "approvalStatus") == "rejected"
    assert s(act(api, o, id_, "complete", {"diagnosis": "Placa queimada"}).expect(200), "status") == "completed"
    # Nothing to charge: delivered without payments
    assert s(act(api, o, id_, "deliver", {}).expect(200), "status") == "delivered"


def test_reopening_and_cancelling_give_the_parts_back(api):
    o = api.signup("Loja A")
    p = part(api, o)
    id_ = api.create(o, SO, service_order(api, o, customer(api, o), [{"productId": p, "quantity": "2"}]))
    move_to(api, o, id_, "in_progress", 200)
    act(api, o, id_, "complete", {"solution": "Feito"}).expect(200)
    assert available(api, o, p) == "3.0000"
    # Reopened: the parts come back and are reserved again
    move_to(api, o, id_, "in_progress", 200)
    stock = balance(api, o, "productId=" + p)
    assert s(stock, "[0].quantity") == "5.0000"
    assert s(stock, "[0].reserved") == "2.0000"
    # Items change while at work; the reservation follows
    changed = api.put(f"{SO}/{id_}/items", {"items": [{"productId": p, "quantity": "1"}]}, o).expect(200)
    assert s(changed, "total") == "50.00"
    assert available(api, o, p) == "4.0000"
    cancelled = act(api, o, id_, "cancel", {"reason": "Cliente desistiu"}).expect(200)
    assert s(cancelled, "status") == "cancelled"
    assert s(cancelled, "stockReserved") == "false"
    assert available(api, o, p) == "5.0000"
    movements = api.get("/v1/stock/movements?sourceId=" + id_, o).expect(200)
    assert all_of(movements, "reason") == ["service_order_return", "service_order"]


def test_a_payment_term_makes_an_open_receivable(api):
    o = api.signup("Loja A")
    c = customer(api, o)
    id_ = api.create(o, SO, service_order(api, o, c, [{"productId": labor(api, o), "quantity": "1"}]))
    move_to(api, o, id_, "in_progress", 200)
    act(api, o, id_, "complete", {"solution": "Feito"}).expect(200)
    act(api, o, id_, "deliver", {}).invalid("payments")
    term = s(api.get("/v1/payment-terms?name=30/60", o).expect(200), "[0].id")
    act(api, o, id_, "deliver", {"paymentTermId": term}).expect(200)
    installments = api.get("/v1/financial-installments?partnerId=" + c, o).expect(200)
    assert all_of(installments, "amount") == ["40.00", "40.00"]
    assert all_of(installments, "status") == ["open", "open"]
    assert s(partner_summary(api, o, c), "openReceivable") == "80.00"


def test_each_one_sees_their_orders(api):
    o = api.signup("Loja A")
    technician = api.member(o, "technician")
    other = api.member(o, "technician")
    seller = api.member(o, "seller")
    id_ = api.create(seller, SO, service_order(api, seller, customer(api, o), []))
    assign = {"technicianId": technician.user_id}
    act(api, o, id_, "assign", assign).expect(200)
    act(api, seller, id_, "assign", assign).expect(403)
    # The technician sees the password; the seller who opened it does not; another technician not at all
    path = f"{SO}/{id_}"
    assert s(api.get(path, technician).expect(200), "equipments[0].passwordHint") == "1234"
    assert at(api.get(path, seller).expect(200), "equipments[0].passwordHint") is None
    api.get(path, other).expect(404)
    assert len(api.get(SO, other).expect(200)) == 0
    assert s(find(api.get(f"{SO}/board", technician).expect(200), "status", "open"), "count") == "1"
    assert s(find(api.get(f"{SO}/board", other).expect(200), "status", "open"), "count") == "0"


def test_orders_are_searched_by_the_equipment(api):
    o = api.signup("Loja A")
    id_ = api.create(o, SO, service_order(api, o, customer(api, o), []))
    for q, expected in {"sn-12": [id_], "carl": [id_], "nada": []}.items():
        assert all_of(api.get(f"{SO}?q={q}", o).expect(200), "id") == expected
    body = {"equipments": [{"equipmentType": "Notebook", "serialNumber": "ABC"}]}
    changed = api.put(f"{SO}/{id_}/equipments", body, o).expect(200)
    assert all_of(at(changed, "equipments"), "equipmentType") == ["Notebook"]
    # The opening hours of the store go on the print; up to 500 characters
    store = api.store(o)
    api.put(f"/v1/stores/{store}", {"name": "Matriz", "openingHours": "x" * 501}, o).expect(422)
    api.put(f"/v1/stores/{store}", {"name": "Matriz", "openingHours": "Seg a sex, 8h às 18h"}, o).expect(204)
    printed = api.get(f"{SO}/{id_}/print", o).expect(200)
    assert s(printed, "customer.name") == "Carlos"
    assert s(printed, "order.code") == "OS-000001"
    assert s(printed, "store.openingHours") == "Seg a sex, 8h às 18h"


def test_the_customer_signs_on_delivery(api):
    o = api.signup("Loja A")
    id_ = api.create(o, SO, service_order(api, o, customer(api, o), []))
    signed = api.upload("PUT", f"{SO}/{id_}/signature", o, "tecnico.png", "kind", "technician").expect(200)
    assert isinstance(at(signed, "technicianSignatureUrl"), str)
    move_to(api, o, id_, "in_progress", 200)
    act(api, o, id_, "complete", {"solution": "Feito"}).expect(200)
    signature = "data:image/png;base64," + base64.b64encode(png_image()).decode()
    delivered = act(api, o, id_, "deliver", {"signature": signature}).expect(200)
    assert s(delivered, "status") == "delivered"
    assert isinstance(at(delivered, "customerSignatureUrl"), str)
    assert "update" in all_of(api.get(f"{SO}/{id_}/revisions", o).expect(200), "type")


def test_photos_and_pdfs_are_attached_to_an_order(api):
    o = api.signup("Loja A")
    other = api.member(o, "technician")
    id_ = api.create(o, SO, service_order(api, o, customer(api, o), []))
    path = f"{SO}/{id_}/attachments"

    def send(session, data: bytes, name: str, kind: str, *fields: str):
        body, content_type = file_form(data, name, kind, *fields)
        return api.send("POST", path, data=body, content_type=content_type, token=session.access)

    # A photo keeps a thumbnail; a PDF is kept as sent; the kind follows the content
    photo = send(
        o, png_image(), "x.png", "image/png", "description", "Tela trincada", "fileName", "entrada.png"
    ).expect(201)
    assert (s(photo, "kind"), s(photo, "fileName"), s(photo, "description")) == (
        "photo",
        "entrada.png",
        "Tela trincada",
    )
    assert isinstance(at(photo, "thumbUrl"), str)
    pdf = send(o, b"%PDF-1.4\n%%EOF\n", "laudo.pdf", "application/pdf", "fileName", "laudo.pdf").expect(201)
    assert (s(pdf, "kind"), s(pdf, "contentType")) == ("document", "application/pdf")
    assert at(pdf, "thumbUrl") is None
    assert all_of(api.get(path, o).expect(200), "id") == [s(photo, "id"), s(pdf, "id")]
    # Neither text, nor a kind out of the list
    send(o, b"hello", "a.txt", "text/plain").problem(415, "unsupported_media_type")
    send(o, png_image(), "x.png", "image/png", "kind", "selfie").invalid("kind")
    # Who does not see the order does not see its files either
    api.get(path, other).expect(404)
    send(other, png_image(), "x.png", "image/png").expect(404)
    # Removed, it leaves the list; another order's attachment is not found here
    api.send("DELETE", f"{path}/{s(pdf, 'id')}", token=o.access).expect(204)
    assert all_of(api.get(path, o).expect(200), "id") == [s(photo, "id")]
    second = api.create(o, SO, service_order(api, o, customer(api, o), []))
    api.send("DELETE", f"{SO}/{second}/attachments/{s(photo, 'id')}", token=o.access).expect(404)
    # A cancelled order takes no more files
    api.post(f"{SO}/{id_}/cancel", {"reason": "Desistiu"}, o).expect(200)
    send(o, png_image(), "x.png", "image/png").problem(409, "invalid_status")
