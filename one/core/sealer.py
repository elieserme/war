"""
Secrets kept in the database, sealed (AES-256-GCM), as the Go API's core.Sealer: the token of the
ACBr API and the credentials of the prefecture of the NFS-e (docs/11). The key is derived from
DJANGO_SECRET_KEY, so a sealed text opens only with the key of the deployment that sealed it.
"""

from __future__ import annotations

import base64
import hashlib
import os

from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from django.conf import settings

NONCE = 12


def _key() -> bytes:
    return hashlib.sha256(b"decisao/sealer/" + settings.SECRET_KEY.encode()).digest()


def seal(secret: str) -> str:
    """The secret encrypted, in base64 (nonce and ciphertext)"""
    nonce = os.urandom(NONCE)
    return base64.b64encode(nonce + AESGCM(_key()).encrypt(nonce, secret.encode(), None)).decode()


def unseal(sealed: str) -> str:
    """The secret of seal; ValueError when it does not open (another key, a damaged text)"""
    try:
        raw = base64.b64decode(sealed)
        return AESGCM(_key()).decrypt(raw[:NONCE], raw[NONCE:], None).decode()
    except Exception as error:  # noqa: BLE001 (InvalidTag, binascii.Error...)
        raise ValueError("sealed secret: does not open") from error
