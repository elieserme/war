"""
The images of the API (docs/02 §9.3): an upload is JPEG, PNG or WebP by content, at most
8000×8000, turned by its EXIF orientation, without metadata, at most 1600 px on the longest
side plus a 320 px thumbnail; written as JPEG (quality 82), or PNG when it has transparency.
The old image is deleted only after the commit of the new one.
"""

from __future__ import annotations

import io
import logging
from dataclasses import dataclass

from django.conf import settings
from django.core.files.base import ContentFile
from django.core.files.storage import default_storage
from django.core.files.storage.memory import InMemoryStorage
from django.db import transaction
from PIL import Image, ImageOps, UnidentifiedImageError

from core import problems
from core.ids import new_id

log = logging.getLogger("decisao")

MAX_INPUT_SIDE = 8000
MAX_SIDE = 1600
THUMB_SIDE = 320
JPEG_QUALITY = 82


class MemoryStorage(InMemoryStorage):
    """The storage of the tests and of development: its URLs are memory://key?ttl=N"""

    def url(self, name):
        return f"memory://{name}?ttl={settings.S3_PRESIGN_TTL_SECONDS}"


def _is_jpeg(b: bytes) -> bool:
    return b[:3] == b"\xff\xd8\xff"


def _is_png(b: bytes) -> bool:
    return b.startswith(b"\x89PNG\r\n\x1a\n")


def _is_webp(b: bytes) -> bool:
    return len(b) >= 12 and b[0:4] == b"RIFF" and b[8:12] == b"WEBP"


def is_image(b: bytes) -> bool:
    """An image process_image takes (JPEG, PNG or WebP, by content)"""
    return _is_jpeg(b) or _is_png(b) or _is_webp(b)


def delete_file(key: str) -> None:
    """Removes one object (a PDF); a failure leaves an orphan, never a failed request"""
    try:
        default_storage.delete(key)
    except Exception:
        log.warning("Could not delete from the storage key=%s", key, exc_info=True)


def invalid_image() -> problems.Problem:
    return problems.invalid("file", "Imagem inválida ou corrompida.")


@dataclass
class Processed:
    image: bytes
    thumbnail: bytes
    content_type: str
    extension: str


def _scale(img: Image.Image, side: int) -> Image.Image:
    w, h = img.size
    longest = max(w, h)
    if longest <= side:
        return img
    ratio = side / longest
    return img.resize((max(round(w * ratio), 1), max(round(h * ratio), 1)), Image.Resampling.LANCZOS)


def process_image(data: bytes) -> Processed:
    if not (_is_jpeg(data) or _is_png(data) or _is_webp(data)):
        raise problems.Problem(
            415, "unsupported_media_type", "Tipo de arquivo não suportado", "Envie uma imagem JPEG, PNG ou WebP."
        )
    try:
        probe = Image.open(io.BytesIO(data))
        width, height = probe.size
    except UnidentifiedImageError, OSError:
        raise invalid_image() from None
    if width > MAX_INPUT_SIDE or height > MAX_INPUT_SIDE:
        raise problems.invalid("file", "A imagem pode ter no máximo 8000×8000 pixels.")
    try:
        source = ImageOps.exif_transpose(Image.open(io.BytesIO(data)))
        source.load()
    except UnidentifiedImageError, OSError:
        raise invalid_image() from None
    alpha = source.mode in ("RGBA", "LA", "PA", "P") and _has_transparency(source)
    scaled = _scale(source, MAX_SIDE)
    thumb = _scale(scaled, THUMB_SIDE)

    def encode(img: Image.Image) -> bytes:
        out = io.BytesIO()
        if alpha:
            img.convert("RGBA").save(out, "PNG")
        else:
            img.convert("RGB").save(out, "JPEG", quality=JPEG_QUALITY)
        return out.getvalue()

    try:
        image, thumbnail = encode(scaled), encode(thumb)
    except OSError:
        raise invalid_image() from None
    if alpha:
        return Processed(image, thumbnail, "image/png", "png")
    return Processed(image, thumbnail, "image/jpeg", "jpg")


def _has_transparency(img: Image.Image) -> bool:
    if img.mode == "P":
        return "transparency" in img.info
    alpha = img.getchannel("A")
    return alpha.getextrema()[0] < 255


def thumbnail_key(key: str) -> str:
    """a/b/0192f7cc.png → a/b/0192f7cc_thumb.png"""
    slash, dot = key.rfind("/"), key.rfind(".")
    if dot > slash:
        return key[:dot] + "_thumb" + key[dot:]
    return key + "_thumb"


def url(key: str | None) -> str | None:
    return default_storage.url(key) if key else None


def thumbnail_url(key: str | None) -> str | None:
    return url(thumbnail_key(key)) if key else None


def check_size(size: int) -> None:
    """413 above MAX_UPLOAD_BYTES, naming the limit"""
    if size > settings.MAX_UPLOAD_BYTES:
        raise problems.Problem(
            413,
            "payload_too_large",
            "Arquivo muito grande",
            f"O arquivo pode ter no máximo {settings.MAX_UPLOAD_BYTES // (1024 * 1024)} MB.",
        )


def delete(key: str) -> None:
    """Removes an image and its thumbnail; a failure leaves an orphan, never a failed request"""
    for each in (key, thumbnail_key(key)):
        try:
            default_storage.delete(each)
        except Exception:
            log.warning("Could not delete from the storage key=%s", each, exc_info=True)


def upload(prefix: str, data: bytes) -> str:
    check_size(len(data))
    processed = process_image(data)
    key = f"{prefix}/{new_id()}.{processed.extension}"
    default_storage.save(key, ContentFile(processed.image))
    try:
        default_storage.save(thumbnail_key(key), ContentFile(processed.thumbnail))
    except Exception:
        delete(key)
        raise
    return key


def replace(prefix: str, data: bytes | None, swap) -> None:
    """Uploads the bytes (None removes the image), then swap(key) stores the key in its
    transaction and returns the key it replaces; the old objects go after the commit, the new
    ones if swap fails"""
    key = upload(prefix, data) if data is not None else None
    try:
        with transaction.atomic():
            previous = swap(key)
    except Exception:
        if key is not None:
            delete(key)
        raise
    if previous and previous != key:
        transaction.on_commit(lambda: delete(previous))


def uploaded_file(request) -> bytes:
    """The file of a multipart/form-data body (the part named file)"""
    return upload_parts(request)[0]


def upload_parts(request) -> tuple[bytes, dict[str, str]]:
    """The file of a multipart/form-data body (the part named file) and its other fields"""
    kind = request.content_type or ""
    if not kind.startswith("multipart/form-data"):
        raise problems.unsupported_media_type()
    from rest_framework.exceptions import ParseError

    try:
        files = request.FILES
    except ParseError as error:
        raise problems.bad_request(str(error.detail)) from None
    part = files.get("file")
    if part is None:
        raise problems.invalid("file", "Envie a imagem no campo file.")
    fields = {name: request.data.get(name) for name in request.data if name != "file"}
    return part.read(), {k: v for k, v in fields.items() if isinstance(v, str)}


def put(key: str, data: bytes, content_type: str) -> None:
    """Writes the bytes as they are (the files of a support ticket), with their content type"""
    content = ContentFile(data)
    content.content_type = content_type
    default_storage.save(key, content)


def presigned(key: str) -> str:
    """A link that reads a private file for S3_PRESIGN_TTL_SECONDS: signed even when the storage
    has a public address (S3_PUBLIC_BASE_URL), as the Go API's PresignedGet"""
    if not hasattr(default_storage, "bucket_name"):
        return default_storage.url(key)
    client = default_storage.connection.meta.client
    return client.generate_presigned_url(
        "get_object",
        Params={"Bucket": default_storage.bucket_name, "Key": key},
        ExpiresIn=settings.S3_PRESIGN_TTL_SECONDS,
    )
