"""
The files of an order (docs/02 §9.4, 07 §10.2), as the Go API's serviceorders/attachments.go: the
photos of the equipment and PDFs. A photo is processed like the images of the products (at most
1600 px, with a 320 px thumbnail); a PDF is kept as sent. They live in the generic Attachment
(entity_type 'service_orders') and are served by presigned links, like the files of the support
tickets.
"""

from __future__ import annotations

import hashlib
import json
from pathlib import Path

from django.db import transaction
from django.db.models import Count

from core import access, documents, images, problems
from core.audit import Tx
from core.http import created, no_content, ok
from core.ids import new_id, path_id
from core.json import instant
from core.models import Attachment
from core.openapi import SCHEMAS
from core.resources import View
from core.spec import Errors, check, max_len
from services.views import ORDER, lock

# The schemas of the Go API's document (api/internal/docs/custom.json), the same contract
SCHEMAS.update(json.loads((Path(__file__).parent / "schemas.json").read_text(encoding="utf-8")))

ENTITY = "service_orders"
MAX_ATTACHMENTS = 30


def is_pdf(data: bytes) -> bool:
    return data.startswith(b"%PDF-")


def view_of(a: Attachment) -> dict:
    return {
        "id": str(a.id),
        "kind": a.kind,
        "fileName": a.file_name,
        "contentType": a.mime_type,
        "size": a.size_bytes,
        "description": a.description,
        "url": images.presigned(a.path),
        "thumbUrl": images.presigned(a.thumb_path) if a.thumb_path else None,
        "createdAt": instant(a.created_at) if a.created_at else None,
        "createdBy": str(a.created_by) if a.created_by else None,
    }


def file_name_of(sent: str, pdf: bool) -> str:
    name = (sent or "").strip().replace("\\", "/").rsplit("/", 1)[-1]
    if not name:
        return "documento.pdf" if pdf else "foto.jpg"
    return name[:255]


class Attachments(View):
    openapi_response = {"GET": "ServiceOrderAttachmentList", "POST": "ServiceOrderAttachment"}
    openapi_form = "ServiceOrderAttachmentForm"
    openapi_created = True

    def get(self, request, id):
        """The files of the order, the oldest first"""
        caller, tenant, id_ = access.start_with_id(request, ORDER.action("read"), id)
        from core import resources

        order = resources.find(ORDER, tenant, id_)
        if order is None:
            raise problems.not_found()
        resources.require_visible(caller, order)
        rows = Attachment.objects.of(tenant).filter(entity_type=ENTITY, entity_id=id_).order_by("created_at", "id")
        return ok([view_of(a) for a in rows])

    def post(self, request, id):
        """A photo (JPEG, PNG or WebP) or a PDF in the file field, with kind, description and fileName"""
        caller = access.authenticate(request)
        data, fields = images.upload_parts(request)
        id_ = path_id(id)
        caller.require(ORDER.action("update"))
        tenant = caller.company()
        images.check_size(len(data))
        image = images.is_image(data)
        pdf = is_pdf(data)
        if not image and not pdf:
            raise problems.Problem(
                415,
                "unsupported_media_type",
                "Tipo de arquivo não suportado",
                "Envie uma foto (JPEG, PNG ou WebP) ou um PDF.",
            )
        kind = (fields.get("kind") or "").strip() or ("photo" if image else "document")
        description = (fields.get("description") or "").strip() or None
        e = Errors()
        if kind not in Attachment.KINDS:
            e.add("kind", "deve ser photo, document ou other")
        check(e, "description", description, [max_len(255)])
        e.check()
        name = file_name_of(fields.get("fileName", ""), pdf)
        attachment_id = new_id()
        prefix = f"{tenant}/service-orders/{id_}/attachments"

        def insert(path: str, thumb: str | None, mime: str):
            with Tx(tenant, caller.user_id) as tx:
                order = lock(caller, tx, id_)
                if order.get("status") == "cancelled":
                    raise documents.invalid_status("cancelled", "anexar")
                count = (
                    Attachment.objects.of(tenant)
                    .filter(entity_type=ENTITY, entity_id=id_)
                    .aggregate(n=Count("id"))["n"]
                )
                if count >= MAX_ATTACHMENTS:
                    raise problems.invalid("file", f"Uma OS tem no máximo {MAX_ATTACHMENTS} anexos.")
                Attachment.objects.create(
                    tenant_id=tenant,
                    id=attachment_id,
                    entity_type=ENTITY,
                    entity_id=id_,
                    kind=kind,
                    path=path,
                    thumb_path=thumb,
                    file_name=name,
                    mime_type=mime,
                    size_bytes=len(data),
                    checksum_sha256=hashlib.sha256(data).hexdigest(),
                    description=description,
                    created_at=tx.now,
                    created_by=caller.user_id,
                    updated_at=tx.now,
                    updated_by=caller.user_id,
                )

        if image:

            def swap(key):
                insert(key, images.thumbnail_key(key), "image/png" if key.endswith(".png") else "image/jpeg")
                return None

            images.replace(prefix, data, swap)
        else:
            key = f"{prefix}/{attachment_id}.pdf"
            images.put(key, data, "application/pdf")
            try:
                insert(key, None, "application/pdf")
            except Exception:
                images.delete_file(key)
                raise
        row = Attachment.objects.of(tenant).get(id=attachment_id)
        return created(view_of(row), request.build_absolute_uri().rstrip("/") + "/" + str(attachment_id))


class AttachmentItem(View):
    def delete(self, request, id, attachment_id):
        """Removes the row, then its objects after the commit"""
        caller, tenant, id_ = access.start_with_id(request, ORDER.action("update"), id)
        attachment_id = path_id(attachment_id)
        with Tx(tenant, caller.user_id) as tx:
            lock(caller, tx, id_)
            row = Attachment.objects.of(tenant).filter(entity_type=ENTITY, entity_id=id_, id=attachment_id).first()
            if row is None:
                raise problems.not_found()
            row.delete()
            path, image = row.path, row.thumb_path is not None
            transaction.on_commit(lambda: images.delete(path) if image else images.delete_file(path))
        return no_content()
