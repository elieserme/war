"""Password hashes (docs/02 §5.2): Argon2id with the OWASP parameters; bcrypt still read"""

from django.contrib.auth.hashers import Argon2PasswordHasher, BCryptPasswordHasher


class Argon2idHasher(Argon2PasswordHasher):
    """m=19456 KiB, t=2, p=1; a hash with other parameters is made again at the next sign-in"""

    time_cost = 2
    memory_cost = 19456
    parallelism = 1


class BcryptHasher(BCryptPasswordHasher):
    pass
