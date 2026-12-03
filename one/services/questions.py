"""
The questionnaire of the opening (docs/04 §11.4), as the Go API's serviceorders/questions.go: each
company registers the questions an order answers when it is opened (who may:
service_order_questions.*, the owner and the admin by default). A question is a free text, a yes or
no, or a choice among its options; required ones must be answered when the order is opened with
connection. The answers are a child of the order that keeps the text and the type of the question
as they were, so a question changed or deactivated later leaves the orders as they were answered. A
question with answers is not deleted (the FK answers 409): it is deactivated.
"""

from __future__ import annotations

from dataclasses import dataclass
from uuid import UUID

from core import problems
from core.hooks import NoHooks
from core.spec import NOT_BLANK, NOT_NULL, F, Kind, Spec, elements, max_len, maximum, minimum, pattern
from services import models

# The answers of a yes_no question
YES, NO = "Sim", "Não"
YES_WORDS = ("sim", "s", "yes", "y", "true")
NO_WORDS = ("não", "nao", "n", "no", "false")

MAX_OPTIONS = 20
MAX_OPTION_LEN = 100


def same(a: str, b: str) -> bool:
    """Equal but for the case (Go's strings.EqualFold)"""
    return a.lower() == b.lower()


class QuestionHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """The options: trimmed, distinct, 2 to 20 for a choice and none for the other types"""
        text = record.get("question")
        record.set("question", text.strip() if isinstance(text, str) else "")
        if record.get("answerType") != "choice":
            record.set("options", [])
            return
        options: list[str] = []
        for option in record.get("options") or []:
            option = option.strip()
            if not option:
                continue
            if any(same(o, option) for o in options):
                raise problems.invalid("options", f'A opção "{option}" está repetida.')
            options.append(option)
        if not 2 <= len(options) <= MAX_OPTIONS:
            raise problems.invalid("options", f"Uma pergunta de escolha tem de 2 a {MAX_OPTIONS} opções.")
        record.set("options", options)


QUESTION = Spec(
    entity="ServiceOrderQuestion",
    model=models.ServiceOrderQuestion,
    permission="service_order_questions",
    fields=[
        F("question").with_(NOT_BLANK, max_len(500)),
        # text, yes_no (answered Sim or Não) or choice (one of the options)
        F("answerType").with_(NOT_NULL, pattern("|".join(models.ANSWER_TYPES))).or_("text"),
        # The options of a choice (2 to 20, each up to 100 characters); empty for the others. A blank
        # option is dropped by the hooks
        F("options", Kind.TEXT_LIST).with_(elements(False, MAX_OPTION_LEN)).or_empty(),
        # Must be answered when the order is opened
        F("required", Kind.BOOL).value(False),
        # The order of the questionnaire (then the id)
        F("position", Kind.SMALLINT).with_(minimum(0), maximum(9999)).value(0),
        # An inactive question is no longer asked
        F("active", Kind.BOOL).value(True),
    ],
    search=["question"],
    hooks=QuestionHooks(),
)


@dataclass
class Question:
    """A question of the company as the answers need it"""

    id: UUID
    text: str
    kind: str
    options: list[str]
    required: bool
    active: bool


def questions(tenant: str) -> list[Question]:
    """The questions of the company, in the order of the questionnaire"""
    rows = (
        models.ServiceOrderQuestion.objects.of(tenant)
        .order_by("position", "id")
        .values_list("id", "question", "answer_type", "options", "required", "active")
    )
    return [Question(*row) for row in rows]


def normalize_answer(q: Question, given: str) -> str | None:
    """The answer as kept: the yes or no in its words (true, sim, yes...), the option as registered;
    None when it is not one of them"""
    if q.kind == "yes_no":
        word = given.lower()
        if word in YES_WORDS:
            return YES
        if word in NO_WORDS:
            return NO
        return None
    if q.kind == "choice":
        return next((option for option in q.options if same(option, given)), None)
    return given


def check_answers(tx, record, existing) -> None:
    """The answers of the order: each one of a question of the company (an active one, unless the
    order already had it), once, answered as its type asks, with the text and the type of the
    question kept; a blank answer is dropped. An answer the order already had, the same, stays as it
    was answered (the question may have changed since). An order opened with connection answers every
    required question; one opened offline (offlineAt, docs/13 §4.3) may lack them, as the device may
    not have had them."""
    if existing is not None and record.body.get("answers") is None:
        # A PUT without answers keeps them
        record.children["answers"] = [dict(row) for row in existing.children.get("answers", [])]
    # The answers the order had, by question
    had: dict = {}
    if existing is not None:
        had = {row["questionId"]: row for row in existing.children.get("answers", []) if row.get("questionId")}
    every = questions(tx.tenant)
    by_id = {q.id: q for q in every}
    position = {q.id: i for i, q in enumerate(every)}
    kept: list[dict] = []
    seen = set()
    for i, row in enumerate(record.children.get("answers", [])):
        field = f"answers[{i}]"
        id_ = row.get("questionId")
        if id_ is None:
            raise problems.invalid(field + ".questionId", "não deve ser nulo")
        q = by_id.get(id_)
        stored = had.get(id_)
        if q is None or (not q.active and stored is None):
            raise problems.invalid(field + ".questionId", "Pergunta não encontrada ou inativa.")
        if id_ in seen:
            raise problems.invalid(field + ".questionId", "A pergunta foi respondida duas vezes.")
        seen.add(id_)
        given = row.get("answer")
        given = given.strip() if isinstance(given, str) else ""
        if not given:
            continue
        if stored is not None and given == stored.get("answer"):
            for name in ("answer", "question", "answerType"):
                row[name] = stored.get(name)
            kept.append(row)
            continue
        answer = normalize_answer(q, given)
        if answer is None:
            message = "Responda Sim ou Não."
            if q.kind == "choice":
                message = "Escolha uma das opções: " + ", ".join(q.options) + "."
            raise problems.invalid(field + ".answer", message)
        row["answer"] = answer
        row["question"] = q.text
        row["answerType"] = q.kind
        kept.append(row)
    # In the order of the questionnaire
    kept.sort(key=lambda row: position[row["questionId"]])
    for n, row in enumerate(kept):
        row["line"] = n + 1
    record.children["answers"] = kept
    if existing is None and record.get("offlineAt") is None:
        answered = {row["questionId"] for row in kept}
        for q in every:
            if q.active and q.required and q.id not in answered:
                raise problems.invalid("answers", f'Responda a pergunta obrigatória "{q.text}".')
