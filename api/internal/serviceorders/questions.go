package serviceorders

// The questionnaire of the opening (04 §11.4): each company registers the questions an order
// answers when it is opened (who may: service_order_questions.*, the owner and the admin by
// default). A question is a free text, a yes or no, or a choice among its options; required
// ones must be answered when the order is opened with connection. The answers are a child of
// the order that keeps the text and the type of the question as they were, so a question
// changed or deactivated later leaves the orders as they were answered. A question with
// answers is not deleted (the FK answers 409): it is deactivated.

import (
	"fmt"
	"slices"
	"strings"

	"github.com/google/uuid"

	"decisao/internal/core"
)

// The answers of a yes_no question
const (
	Yes = "Sim"
	No  = "Não"
)

const (
	maxOptions   = 20
	maxOptionLen = 100
)

var answerTypes = []string{"text", "yes_no", "choice"}

var Question = core.Spec{
	Entity:     "ServiceOrderQuestion",
	Table:      "service_order_question",
	Permission: "service_order_questions",
	Fields: []core.Field{
		core.F("question", "question", core.Text).With(core.NotBlank, core.Max(500)),
		// text, yes_no (answered Sim or Não) or choice (one of the options)
		core.F("answerType", "answer_type", core.Text).With(core.NotNull, core.Pattern(strings.Join(answerTypes, "|"))).Or("text"),
		// The options of a choice (2 to 20, each up to 100 characters; the blank ones dropped); empty
		// for the others
		core.F("options", "options", core.TextList).With(core.Elements(false, maxOptionLen)).OrEmpty(),
		// Must be answered when the order is opened
		core.F("required", "required", core.Bool).Value(false),
		// The order of the questionnaire (then the id)
		core.F("position", "position", core.SmallInt).With(core.Min(0), core.MaxValue(9999)).Value(0),
		// An inactive question is no longer asked
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"question"},
	Hooks:  questionHooks{},
}

type questionHooks struct{ core.NoHooks }

// The options: trimmed, distinct, 2 to 20 for a choice and none for the other types
func (questionHooks) Validate(_ *core.Tx, _ *core.Caller, record, _ *core.Record) error {
	record.Set("question", strings.TrimSpace(textOf(record.Get("question"))))
	kind, _ := record.Text("answerType")
	given, _ := record.Get("options").([]string)
	if kind != "choice" {
		record.Set("options", []string{})
		return nil
	}
	options := []string{}
	for _, option := range given {
		option = strings.TrimSpace(option)
		if option == "" {
			continue
		}
		if slices.ContainsFunc(options, func(o string) bool { return strings.EqualFold(o, option) }) {
			return core.Invalid("options", fmt.Sprintf("A opção \"%s\" está repetida.", option))
		}
		options = append(options, option)
	}
	if len(options) < 2 || len(options) > maxOptions {
		return core.Invalid("options", fmt.Sprintf("Uma pergunta de escolha tem de 2 a %d opções.", maxOptions))
	}
	record.Set("options", options)
	return nil
}

func textOf(v any) string { s, _ := v.(string); return s }

// question is a question of the company as the answers need it
type question struct {
	id       uuid.UUID
	text     string
	kind     string
	options  []string
	required bool
	active   bool
}

// questions are the questions of the company, in the order of the questionnaire
func questions(tx *core.Tx) ([]question, error) {
	rows, err := tx.Query(tx.Ctx(), `select id, question, answer_type, options, required, active from service_order_question
		where tenant_id = $1 order by position, id`, tx.Tenant)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	var list []question
	for rows.Next() {
		var q question
		if err := rows.Scan(&q.id, &q.text, &q.kind, &q.options, &q.required, &q.active); err != nil {
			return nil, core.DBErr(err)
		}
		list = append(list, q)
	}
	return list, core.DBErr(rows.Err())
}

// normalizeAnswer is the answer as kept: the yes or no in its words (true, sim, yes...), the
// option as registered
func normalizeAnswer(q question, given string) (string, bool) {
	switch q.kind {
	case "yes_no":
		switch strings.ToLower(given) {
		case "sim", "s", "yes", "y", "true":
			return Yes, true
		case "não", "nao", "n", "no", "false":
			return No, true
		}
		return "", false
	case "choice":
		for _, option := range q.options {
			if strings.EqualFold(option, given) {
				return option, true
			}
		}
		return "", false
	}
	return given, true
}

// checkAnswers takes the answers of the order: each one of a question of the company (an active
// one, unless the order already had it), once, answered as its type asks, with the text and the
// type of the question kept; a blank answer is dropped. An answer the order already had, the
// same, stays as it was answered (the question may have changed since). An order opened with
// connection answers every required question; one opened offline (offlineAt, 13 §4.3) may lack
// them, as the device may not have had them.
func checkAnswers(tx *core.Tx, record, existing *core.Record) error {
	child := answers()
	if existing != nil && record.Children[2] == nil {
		// A PUT without answers keeps them
		record.Children[2] = make([]core.ChildRecord, 0, len(existing.Children[2]))
		for _, row := range existing.Children[2] {
			record.Children[2] = append(record.Children[2], core.ChildRecord{ID: row.ID, Values: slices.Clone(row.Values)})
		}
	}
	// The answers the order had, by question
	had := map[uuid.UUID]core.ChildRecord{}
	if existing != nil {
		for _, row := range existing.Children[2] {
			if id := uuidOf(row.Get(child, "questionId")); id != nil {
				had[*id] = row
			}
		}
	}
	all, err := questions(tx)
	if err != nil {
		return err
	}
	byID := map[uuid.UUID]question{}
	for _, q := range all {
		byID[q.id] = q
	}
	position := map[uuid.UUID]int{}
	for i, q := range all {
		position[q.id] = i
	}
	kept := []core.ChildRecord{}
	seen := map[uuid.UUID]bool{}
	for i, row := range record.Children[2] {
		field := fmt.Sprintf("answers[%d]", i)
		id := uuidOf(row.Get(child, "questionId"))
		if id == nil {
			return core.Invalid(field+".questionId", "não deve ser nulo")
		}
		q, found := byID[*id]
		stored, answered := had[*id]
		if !found || (!q.active && !answered) {
			return core.Invalid(field+".questionId", "Pergunta não encontrada ou inativa.")
		}
		if seen[*id] {
			return core.Invalid(field+".questionId", "A pergunta foi respondida duas vezes.")
		}
		seen[*id] = true
		given := strings.TrimSpace(textOf(row.Get(child, "answer")))
		if given == "" {
			continue
		}
		if answered && given == textOf(stored.Get(child, "answer")) {
			for _, name := range []string{"answer", "question", "answerType"} {
				row.Set(child, name, stored.Get(child, name))
			}
			kept = append(kept, row)
			continue
		}
		answer, ok := normalizeAnswer(q, given)
		if !ok {
			message := "Responda Sim ou Não."
			if q.kind == "choice" {
				message = "Escolha uma das opções: " + strings.Join(q.options, ", ") + "."
			}
			return core.Invalid(field+".answer", message)
		}
		row.Set(child, "answer", answer)
		row.Set(child, "question", q.text)
		row.Set(child, "answerType", q.kind)
		kept = append(kept, row)
	}
	// In the order of the questionnaire
	slices.SortStableFunc(kept, func(a, b core.ChildRecord) int {
		return position[*uuidOf(a.Get(child, "questionId"))] - position[*uuidOf(b.Get(child, "questionId"))]
	})
	for i := range kept {
		kept[i].Set(child, "line", int64(i+1))
	}
	record.Children[2] = kept
	if existing == nil && record.Get("offlineAt") == nil {
		answered := map[uuid.UUID]bool{}
		for _, row := range kept {
			answered[*uuidOf(row.Get(child, "questionId"))] = true
		}
		for _, q := range all {
			if q.active && q.required && !answered[q.id] {
				return core.Invalid("answers", fmt.Sprintf("Responda a pergunta obrigatória \"%s\".", q.text))
			}
		}
	}
	return nil
}
