"""The first operator of the platform: python manage.py create_operator e-mail "Name" (the password
is asked, or read from OPERATOR_PASSWORD)"""

import getpass
import os

from django.core.management.base import BaseCommand, CommandError
from django.db import transaction

from accounts.passwords import policy_errors
from core import problems
from operators.auth import create_account


class Command(BaseCommand):
    help = "Creates a platform operator (it sets up its TOTP at the first sign-in)"

    def add_arguments(self, parser):
        parser.add_argument("email")
        parser.add_argument("name")

    def handle(self, *args, **options):
        email = options["email"].strip().lower()
        password = os.environ.get("OPERATOR_PASSWORD") or getpass.getpass("Senha: ")
        errors = policy_errors(password, email)
        if errors:
            raise CommandError(" ".join(errors))
        try:
            with transaction.atomic():
                user = create_account(None, email, options["name"].strip(), password)
        except problems.Problem as problem:
            raise CommandError(problem.detail) from None
        self.stdout.write(f"Operator {user.email} created ({user.id})")
