"""
What the documents of the company add to a resource (Go's core/document.go): a number of their
sequence (TRF-000001), a status that says whether they may still be changed or deleted, and the
actions that move them along (complete, cancel), each in a transaction holding the document
locked.
"""

from dataclasses import dataclass

from django.db.models import F

from core import access, problems, resources
from core.audit import Tx
from core.http import ok
from core.ids import path_id
from core.models import DocumentSequence
from core.spec import Record, Spec


def next_number(tx, key: str) -> tuple[int, str]:
    """The next number of the sequence and its code: (1, "TRF-000001")"""
    rows = DocumentSequence.objects.filter(tenant_id=tx.tenant, key=key)
    sequence = rows.select_for_update().first()
    if sequence is None:
        raise RuntimeError(f"no document sequence {key}")
    number = sequence.next_value
    rows.update(next_value=F("next_value") + 1)
    return number, f"{sequence.prefix}{number:0{max(sequence.padding, 0)}d}"


def number(tx, record: Record, key: str) -> bool:
    """Sets number and code from the sequence on a new document (True); a restored one keeps them"""
    if record.get("number") is not None:
        return False
    value, code = next_number(tx, key)
    record.set("number", value)
    record.set("code", code)
    return True


def invalid_status(status: str, action: str) -> problems.Problem:
    return problems.conflict("invalid_status", f"Não é possível {action} um documento em {status}.")


def require_editable(existing: Record, *editable: str) -> None:
    """409 unless the stored document is in one of the statuses that may be changed"""
    status = existing.get("status")
    if status not in editable:
        raise problems.conflict("invalid_status", f"Um documento em {status} não pode ser alterado nem excluído.")


@dataclass
class Action:
    """An action on a document: the caller, the transaction, the stored document (locked) and a
    copy to change"""

    caller: object
    tx: Tx
    existing: Record
    record: Record

    @property
    def status(self) -> str:
        return self.record.get("status")


def run(request, id: str, spec: Spec, permission: str, body) -> object:
    """Reads the id of the path, checks the permission, locks the document and runs body(action);
    then stores the changed document, commits, and answers it as it ends"""
    caller = access.authenticate(request)
    id_ = path_id(id)
    caller.require(permission)
    tenant = caller.company()
    with Tx(tenant, caller.user_id) as tx:
        existing = resources.find(spec, tenant, id_, lock=True)
        if existing is None:
            raise problems.not_found()
        resources.require_visible(caller, existing)
        action = Action(caller, tx, existing, existing.clone())
        body(action)
        resources.write(tx, existing, action.record)
    spec.hooks.after_write()
    return ok(resources.answer(caller, spec, id_))
