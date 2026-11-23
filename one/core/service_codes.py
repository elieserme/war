"""
The national service list of the NFS-e (docs/11 §11.2): the códigos de tributação nacional of 6
digits (item, subitem and desdobro), from ANEXO_B-NBS2-LISTA_SERVICO_NACIONAL-SNNFSe-v1.01-20260122 of
the portal of the NFS-e. The same file as the Go API's internal/util/servicecodes.json.
"""

from __future__ import annotations

import json
import re
import unicodedata
from pathlib import Path

from django.urls import path

from core import access, problems
from core.http import ok, origin_of
from core.resources import View

CODES: list[dict] = json.loads((Path(__file__).parent / "service_codes.json").read_text(encoding="utf-8"))
BY_CODE = {c["code"]: c for c in CODES}
NOT_DIGIT = re.compile(r"\D")
CODE_TEXT = re.compile(r"^[\d. -]+$")


def fold(text: str) -> str:
    """A text in lower case and without accents"""
    return "".join(ch for ch in unicodedata.normalize("NFD", text.lower()) if unicodedata.category(ch) != "Mn")


FOLDED = {c["code"]: fold(c["description"] + " " + c["item"]) for c in CODES}


def find(text: str | None) -> dict | None:
    """The code of the list, typed with or without the dots"""
    return BY_CODE.get(NOT_DIGIT.sub("", text or ""))


def search(q: str | None, limit: int = 20) -> list[dict]:
    """Up to limit codes starting with the digits of q (with or without dots), or whose description has
    every word of q; without q, the first ones"""
    q = (q or "").strip()
    digits = NOT_DIGIT.sub("", q)
    by_code = bool(digits) and bool(CODE_TEXT.match(q))
    words = fold(q).split()
    found = []
    for c in CODES:
        match = c["code"].startswith(digits) if by_code else all(w in FOLDED[c["code"]] for w in words)
        if match:
            found.append(c)
            if len(found) == limit:
                break
    return found


class ServiceCodes(View):
    def get(self, request):
        access.authenticate(request)
        return ok(search(origin_of(request).param("q")))


class ServiceCode(View):
    def get(self, request, code):
        access.authenticate(request)
        found = find(code)
        if found is None:
            raise problems.not_found()
        return ok(found)


urlpatterns = [
    path("v1/utils/service-codes", ServiceCodes.as_view()),
    path("v1/utils/service-codes/<str:code>", ServiceCode.as_view()),
]
