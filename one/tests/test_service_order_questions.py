"""The questionnaire of the opening of the service orders (docs/04 §11.4), from
e2e/service_order_questions_test.go"""

from datetime import UTC, datetime, timedelta

from tests.conftest import all_of, at, s
from tests.test_services import customer, service_order

SOQ = "/v1/service-order-questions"
SO = "/v1/service-orders"


def test_the_company_registers_the_questions_of_the_opening(api):
    o = api.signup("Loja A")
    # A choice has 2 to 20 distinct options; the other types keep none
    api.post(SOQ, {"question": "Cor?", "answerType": "choice", "options": ["Preto"]}, o).invalid("options")
    api.post(SOQ, {"question": "Cor?", "answerType": "choice", "options": ["Preto", "preto"]}, o).invalid("options")
    api.post(SOQ, {"question": "Cor?", "answerType": "date"}, o).invalid("answerType")
    api.post(SOQ, {"question": " "}, o).invalid("question")
    body = {"question": "Liga?", "answerType": "yes_no", "options": ["x", "y"], "position": 1}
    yes_no = api.post(SOQ, body, o).expect(201)
    assert at(yes_no, "options") == []
    assert s(yes_no, "required") == "false"
    assert s(yes_no, "active") == "true"
    body = {"question": "Cor?", "answerType": "choice", "options": [" Preto ", "Branco", ""], "position": 2}
    choice = api.create(o, SOQ, body)
    assert all_of(api.get(SOQ + "?sort=position", o).expect(200), "question") == ["Liga?", "Cor?"]
    assert at(api.get(f"{SOQ}/{choice}", o).expect(200), "options") == ["Preto", "Branco"]
    # Who opens orders reads them; only who may registers them
    seller = api.member(o, "seller")
    technician = api.member(o, "technician")
    assert len(api.get(SOQ, seller).expect(200)) == 2
    assert len(api.get(SOQ, technician).expect(200)) == 2
    api.post(SOQ, {"question": "Senha?"}, seller).expect(403)
    api.delete(f"{SOQ}/{choice}", technician).expect(403)
    admin = api.member(o, "admin")
    api.post(SOQ, {"question": "Senha?"}, admin).expect(201)


def test_an_order_is_opened_with_the_questionnaire(api):
    o = api.signup("Loja A")
    works = api.create(
        o, SOQ, {"question": "O aparelho liga?", "answerType": "yes_no", "required": True, "position": 1}
    )
    color = api.create(
        o, SOQ, {"question": "Cor", "answerType": "choice", "options": ["Preto", "Branco"], "position": 2}
    )
    notes = api.create(o, SOQ, {"question": "Observações", "position": 3})
    c = customer(api, o)

    def opening(answers) -> dict:
        body = service_order(api, o, c, [])
        body["answers"] = answers
        return body

    # The required question must be answered; the answer of its type
    api.post(SO, opening([{"questionId": color, "answer": "Preto"}]), o).invalid("answers")
    api.post(SO, opening([{"questionId": works, "answer": " "}]), o).invalid("answers")
    api.post(SO, opening([{"questionId": works, "answer": "talvez"}]), o).invalid("answers[0].answer")
    answers = [{"questionId": works, "answer": "sim"}, {"questionId": color, "answer": "Azul"}]
    api.post(SO, opening(answers), o).invalid("answers[1].answer")
    answers = [{"questionId": works, "answer": "sim"}, {"questionId": works, "answer": "não"}]
    api.post(SO, opening(answers), o).invalid("answers[1].questionId")
    answers = [{"questionId": works, "answer": "sim"}, {"questionId": c, "answer": "x"}]
    api.post(SO, opening(answers), o).invalid("answers[1].questionId")
    # Kept in the order of the questionnaire, with the text and the type of the question; a blank
    # answer is dropped
    answers = [
        {"questionId": notes, "answer": " "},
        {"questionId": color, "answer": "branco"},
        {"questionId": works, "answer": "yes"},
    ]
    order = api.post(SO, opening(answers), o).expect(201)
    id_ = s(order, "id")
    assert all_of(at(order, "answers"), "question") == ["O aparelho liga?", "Cor"]
    assert all_of(at(order, "answers"), "answer") == ["Sim", "Branco"]
    assert all_of(at(order, "answers"), "answerType") == ["yes_no", "choice"]
    assert all_of(at(order, "answers"), "line") == ["1", "2"]
    # On the print too
    printed = api.get(f"{SO}/{id_}/print", o).expect(200)
    assert all_of(at(printed, "order.answers"), "answer") == ["Sim", "Branco"]
    # A question changed or deactivated later leaves the answers as they were; one with answers is
    # not deleted
    changed = {
        "question": "Cor do aparelho",
        "answerType": "choice",
        "options": ["Preto", "Branco"],
        "position": 2,
        "active": False,
    }
    api.put(f"{SOQ}/{color}", changed, o).expect(204)
    api.delete(f"{SOQ}/{color}", o).expect(409)
    stored = api.get(f"{SO}/{id_}", o).expect(200)
    assert all_of(at(stored, "answers"), "question") == ["O aparelho liga?", "Cor"]
    # A PUT without answers keeps them; with answers, replaces them (an inactive question the order
    # had stays answerable, a new one is not)
    body = opening(None)
    del body["answers"]
    api.put(f"{SO}/{id_}", body, o).expect(204)
    kept = at(api.get(f"{SO}/{id_}", o).expect(200), "answers")
    assert all_of(kept, "answer") == ["Sim", "Branco"]
    assert all_of(kept, "question") == ["O aparelho liga?", "Cor"]
    # The same answers sent again stay as answered; a changed one takes the question as it is now
    answers = [{"questionId": works, "answer": "Sim"}, {"questionId": color, "answer": "Branco"}]
    api.put(f"{SO}/{id_}", opening(answers), o).expect(204)
    resent = at(api.get(f"{SO}/{id_}", o).expect(200), "answers")
    assert all_of(resent, "question") == ["O aparelho liga?", "Cor"]
    answers = [
        {"questionId": works, "answer": "não"},
        {"questionId": color, "answer": "Preto"},
        {"questionId": notes, "answer": "Tela riscada"},
    ]
    api.put(f"{SO}/{id_}", opening(answers), o).expect(204)
    changed = at(api.get(f"{SO}/{id_}", o).expect(200), "answers")
    assert all_of(changed, "answer") == ["Não", "Preto", "Tela riscada"]
    assert all_of(changed, "question") == ["O aparelho liga?", "Cor do aparelho", "Observações"]
    other = api.create(o, SO, opening([{"questionId": works, "answer": "sim"}]))
    answers = [{"questionId": works, "answer": "sim"}, {"questionId": color, "answer": "Preto"}]
    api.put(f"{SO}/{other}", opening(answers), o).invalid("answers[1].questionId")
    # Opened offline, the required ones may be missing (the device may not have had them)
    offline = opening([])
    offline["offlineAt"] = (datetime.now(UTC) - timedelta(hours=1)).isoformat()
    assert at(api.post(SO, offline, o).expect(201), "answers") == []
    # Without questions, an order opens as before
    b = api.signup("Loja B")
    assert at(api.post(SO, service_order(api, b, customer(api, b), []), b).expect(201), "answers") == []
