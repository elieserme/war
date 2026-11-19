"""The password policy (docs/02 §5.2), with the messages of the Go API"""

from django.core.exceptions import ValidationError

from core.text import utf16_len


def policy_errors(password: str | None, email: str = "") -> list[str]:
    errors = []
    length = utf16_len(password) if password is not None else 0
    if password is None or length < 8:
        errors.append("A senha deve ter ao menos 8 caracteres.")
    elif length > 128:
        errors.append("A senha deve ter no máximo 128 caracteres.")
    if password is not None:
        letter = any(c.isalpha() for c in password)
        digit = any(c.isnumeric() for c in password)
        if not letter or not digit:
            errors.append("A senha deve ter ao menos uma letra e um número.")
        if email and password.strip().lower() == email.strip().lower():
            errors.append("A senha não pode ser igual ao e-mail.")
    return errors


class PolicyValidator:
    """The policy as a Django validator (the admin, allauth)"""

    def validate(self, password, user=None):
        errors = policy_errors(password, getattr(user, "email", "") or "")
        if errors:
            raise ValidationError(errors)

    def get_help_text(self):
        return "De 8 a 128 caracteres, com ao menos uma letra e um número; diferente do e-mail."
