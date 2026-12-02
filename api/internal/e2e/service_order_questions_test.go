package e2e_test

// The questionnaire of the opening of the service orders (04 §11.4)

import (
	"testing"
	"time"
)

func TestTheCompanyRegistersTheQuestionsOfTheOpening(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	// A choice has 2 to 20 distinct options; the other types keep none
	api.post("/v1/service-order-questions", M{"question": "Cor?", "answerType": "choice", "options": A{"Preto"}}, o).Invalid("options")
	api.post("/v1/service-order-questions", M{"question": "Cor?", "answerType": "choice", "options": A{"Preto", "preto"}}, o).Invalid("options")
	api.post("/v1/service-order-questions", M{"question": "Cor?", "answerType": "date"}, o).Invalid("answerType")
	api.post("/v1/service-order-questions", M{"question": " "}, o).Invalid("question")
	yesNo := api.post("/v1/service-order-questions", M{"question": "Liga?", "answerType": "yes_no", "options": A{"x", "y"}, "position": 1}, o).Expect(201)
	eq(t, size(t, at(yesNo, "options")), 0)
	eq(t, s(t, yesNo, "required"), "false")
	eq(t, s(t, yesNo, "active"), "true")
	choice := api.create(o, "/v1/service-order-questions", M{"question": "Cor?", "answerType": "choice", "options": A{" Preto ", "Branco", ""}, "position": 2})
	eqList(t, all(t, api.get("/v1/service-order-questions?sort=position", o).Expect(200), "question"), "Liga?", "Cor?")
	eqJSON(t, at(api.get("/v1/service-order-questions/"+choice, o).Expect(200), "options"), `["Preto", "Branco"]`)
	// Who opens orders reads them; only who may registers them
	seller := api.member(o, "seller")
	technician := api.member(o, "technician")
	eq(t, size(t, api.get("/v1/service-order-questions", seller).Expect(200)), 2)
	eq(t, size(t, api.get("/v1/service-order-questions", technician).Expect(200)), 2)
	api.post("/v1/service-order-questions", M{"question": "Senha?"}, seller).Expect(403)
	api.delete("/v1/service-order-questions/"+choice, technician).Expect(403)
	admin := api.member(o, "admin")
	api.post("/v1/service-order-questions", M{"question": "Senha?"}, admin).Expect(201)
}

func TestAnOrderIsOpenedWithTheQuestionnaire(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	works := api.create(o, "/v1/service-order-questions", M{"question": "O aparelho liga?", "answerType": "yes_no", "required": true, "position": 1})
	color := api.create(o, "/v1/service-order-questions", M{"question": "Cor", "answerType": "choice", "options": A{"Preto", "Branco"}, "position": 2})
	notes := api.create(o, "/v1/service-order-questions", M{"question": "Observações", "position": 3})
	c := customer(api, o)
	open := func(answers A) M {
		body := serviceOrder(api, o, c, A{})
		body["answers"] = answers
		return body
	}
	// The required question must be answered; the answer of its type
	api.post("/v1/service-orders", open(A{M{"questionId": color, "answer": "Preto"}}), o).Invalid("answers")
	api.post("/v1/service-orders", open(A{M{"questionId": works, "answer": " "}}), o).Invalid("answers")
	api.post("/v1/service-orders", open(A{M{"questionId": works, "answer": "talvez"}}), o).Invalid("answers[0].answer")
	api.post("/v1/service-orders", open(A{M{"questionId": works, "answer": "sim"}, M{"questionId": color, "answer": "Azul"}}), o).Invalid("answers[1].answer")
	api.post("/v1/service-orders", open(A{M{"questionId": works, "answer": "sim"}, M{"questionId": works, "answer": "não"}}), o).Invalid("answers[1].questionId")
	api.post("/v1/service-orders", open(A{M{"questionId": works, "answer": "sim"}, M{"questionId": c, "answer": "x"}}), o).Invalid("answers[1].questionId")
	// Kept in the order of the questionnaire, with the text and the type of the question; a
	// blank answer is dropped
	order := api.post("/v1/service-orders", open(A{M{"questionId": notes, "answer": " "}, M{"questionId": color, "answer": "branco"},
		M{"questionId": works, "answer": "yes"}}), o).Expect(201)
	id := s(t, order, "id")
	eqList(t, all(t, at(order, "answers"), "question"), "O aparelho liga?", "Cor")
	eqList(t, all(t, at(order, "answers"), "answer"), "Sim", "Branco")
	eqList(t, all(t, at(order, "answers"), "answerType"), "yes_no", "choice")
	eqList(t, all(t, at(order, "answers"), "line"), "1", "2")
	// On the print too
	eqList(t, all(t, at(api.get("/v1/service-orders/"+id+"/print", o).Expect(200), "order.answers"), "answer"), "Sim", "Branco")
	// A question changed or deactivated later leaves the answers as they were; one with
	// answers is not deleted
	api.put("/v1/service-order-questions/"+color, M{"question": "Cor do aparelho", "answerType": "choice", "options": A{"Preto", "Branco"}, "position": 2, "active": false}, o).Expect(204)
	api.delete("/v1/service-order-questions/"+color, o).Expect(409)
	stored := api.get("/v1/service-orders/"+id, o).Expect(200)
	eqList(t, all(t, at(stored, "answers"), "question"), "O aparelho liga?", "Cor")
	// A PUT without answers keeps them; with answers, replaces them (an inactive question the
	// order had stays answerable, a new one is not)
	body := open(nil)
	delete(body, "answers")
	api.put("/v1/service-orders/"+id, body, o).Expect(204)
	kept := at(api.get("/v1/service-orders/"+id, o).Expect(200), "answers")
	eqList(t, all(t, kept, "answer"), "Sim", "Branco")
	eqList(t, all(t, kept, "question"), "O aparelho liga?", "Cor")
	// The same answers sent again stay as answered; a changed one takes the question as it is now
	api.put("/v1/service-orders/"+id, open(A{M{"questionId": works, "answer": "Sim"}, M{"questionId": color, "answer": "Branco"}}), o).Expect(204)
	eqList(t, all(t, at(api.get("/v1/service-orders/"+id, o).Expect(200), "answers"), "question"), "O aparelho liga?", "Cor")
	api.put("/v1/service-orders/"+id, open(A{M{"questionId": works, "answer": "não"}, M{"questionId": color, "answer": "Preto"},
		M{"questionId": notes, "answer": "Tela riscada"}}), o).Expect(204)
	changed := at(api.get("/v1/service-orders/"+id, o).Expect(200), "answers")
	eqList(t, all(t, changed, "answer"), "Não", "Preto", "Tela riscada")
	eqList(t, all(t, changed, "question"), "O aparelho liga?", "Cor do aparelho", "Observações")
	other := api.create(o, "/v1/service-orders", open(A{M{"questionId": works, "answer": "sim"}}))
	api.put("/v1/service-orders/"+other, open(A{M{"questionId": works, "answer": "sim"}, M{"questionId": color, "answer": "Preto"}}), o).Invalid("answers[1].questionId")
	// Opened offline, the required ones may be missing (the device may not have had them)
	offline := open(A{})
	offline["offlineAt"] = time.Now().Add(-time.Hour).UTC().Format(time.RFC3339)
	eq(t, size(t, at(api.post("/v1/service-orders", offline, o).Expect(201), "answers")), 0)
	// Without questions, an order opens as before
	b := api.signup("Loja B")
	eq(t, size(t, at(api.post("/v1/service-orders", serviceOrder(api, b, customer(api, b), A{}), b).Expect(201), "answers")), 0)
}
