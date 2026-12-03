"""
The adapter of allauth.mfa (settings.MFA_ADAPTER): the TOTP secrets of the users and of the platform
accounts are sealed in the database (AES-256-GCM, core.sealer), as the Go API's core.Sealer does, so
a copy of the database alone does not give the second factor. allauth's default adapter keeps them
in the clear (its encrypt() returns the text as it is).

A sealed secret is PREFIX and the text of core.sealer.seal; migration 0010 of accounts sealed the
secrets kept before. A secret without the prefix, or that does not open (another DJANGO_SECRET_KEY),
is refused: ValueError.
"""

from __future__ import annotations

from allauth.mfa.adapter import DefaultMFAAdapter

from core import sealer

PREFIX = "sealed:"


def seal(secret: str) -> str:
    return PREFIX + sealer.seal(secret)


def unseal(text: str) -> str:
    if not text.startswith(PREFIX):
        raise ValueError("MFA secret: not sealed")
    return sealer.unseal(text[len(PREFIX) :])


class MFAAdapter(DefaultMFAAdapter):
    def encrypt(self, text: str) -> str:
        return seal(text)

    def decrypt(self, encrypted_text: str) -> str:
        return unseal(encrypted_text)
