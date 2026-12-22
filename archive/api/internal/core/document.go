package core

import (
	"fmt"

	"github.com/gofiber/fiber/v3"
)

// What the documents of the company add to a resource: a number of their sequence
// (TRF-000001), a status that says whether they may still be changed or deleted, and the
// actions that move them along (complete, cancel), each in a transaction holding the document
// locked.

// NextNumber is the next number of the sequence and its code: (1, "TRF-000001")
func NextNumber(tx *Tx, key string) (int64, string, error) {
	var number int64
	var prefix string
	var padding int16
	err := tx.Row("update document_sequence set next_value = next_value + 1 where tenant_id = $1 and key = $2 "+
		"returning next_value - 1, prefix, padding", tx.Tenant, key).Scan(&number, &prefix, &padding)
	if IsNoRows(err) {
		return 0, "", Internalf("no document sequence %s", key)
	}
	if err != nil {
		return 0, "", DBErr(err)
	}
	return number, fmt.Sprintf("%s%0*d", prefix, max(int(padding), 0), number), nil
}

// Number sets number and code from the sequence on a new document (true); a restored one
// keeps them
func Number(tx *Tx, record *Record, key string) (bool, error) {
	if record.Get("number") != nil {
		return false, nil
	}
	number, code, err := NextNumber(tx, key)
	if err != nil {
		return false, err
	}
	record.Set("number", number)
	record.Set("code", code)
	return true, nil
}

func InvalidStatus(status, action string) *Problem {
	return Conflict("invalid_status", fmt.Sprintf("Não é possível %s um documento em %s.", action, status))
}

// RequireEditable is 409 unless the stored document is in one of the statuses that may be
// changed
func RequireEditable(existing *Record, editable ...string) error {
	status, _ := existing.Text("status")
	for _, s := range editable {
		if s == status {
			return nil
		}
	}
	return Conflict("invalid_status", fmt.Sprintf("Um documento em %s não pode ser alterado nem excluído.", status))
}

// Action is an action on a document: the transaction, the stored document locked and a copy
// to change
type Action struct {
	Caller   *Caller
	Tx       *Tx
	Existing *Record
	Record   *Record
}

// Status is the status of the document
func (a *Action) Status() string { s, _ := a.Record.Text("status"); return s }

// BeginAction reads the id of the path, checks the permission and locks the document; the
// caller defers Close on the transaction
func BeginAction(app *App, c fiber.Ctx, spec *Spec, permission string) (*Action, error) {
	caller, err := app.Authenticate(c)
	if err != nil {
		return nil, err
	}
	id, err := PathID(c, "id")
	if err != nil {
		return nil, err
	}
	if err := caller.Require(permission); err != nil {
		return nil, err
	}
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := Begin(c.Context(), app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	existing, err := Find(tx.Ctx(), tx, spec, id, true)
	if err == nil && existing == nil {
		err = NotFound()
	}
	if err == nil {
		err = RequireVisible(app, caller, existing)
	}
	if err != nil {
		tx.Close()
		return nil, err
	}
	return &Action{Caller: caller, Tx: tx, Existing: existing, Record: existing.Clone()}, nil
}

// Finish stores the changed document, commits, and answers it as it ends
func (a *Action) Finish(app *App, c fiber.Ctx) error {
	spec := a.Existing.Spec
	if err := Write(a.Tx, a.Existing, a.Record); err != nil {
		return err
	}
	if err := a.Tx.Commit(); err != nil {
		return err
	}
	spec.Hooks.AfterWrite(app)
	view, err := Answer(c.Context(), app, a.Caller, spec, a.Existing.Id())
	if err != nil {
		return err
	}
	return OK(c, view)
}
