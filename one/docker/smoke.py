"""
The smoke test of the image (job one-image of .github/workflows/one.yml), run inside the api
container against itself: health, the basics of a company (signup, me, a record, the
subscription) and the platform refusing a company token. Exits 1 on the first failure.
"""

import json
import sys
import time
import urllib.error
import urllib.request
import uuid

BASE = "http://localhost:8080"


def call(method, path, body=None, token=""):
    data = json.dumps(body).encode() if body is not None else None
    headers = {"Accept": "application/json", "Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    request = urllib.request.Request(BASE + path, data=data, method=method, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=10) as response:
            raw = response.read()
            return response.status, json.loads(raw) if raw else None
    except urllib.error.HTTPError as error:
        raw = error.read()
        return error.code, json.loads(raw) if raw else None


def expect(status, wanted, what, body):
    if status != wanted:
        print(f"FAIL {what}: {status} {body}")
        sys.exit(1)
    print(f"ok   {what}")


def cnpj() -> str:
    value = "1" + uuid.uuid4().hex[:6].upper() + "00001"
    for _ in range(2):
        weight, total = len(value) - 7, 0
        for c in value:
            total += (ord(c) - 48) * weight
            weight = 9 if weight == 2 else weight - 1
        rest = total % 11
        value += "0" if rest < 2 else str(11 - rest)
    return value


for _ in range(60):
    try:
        status, body = call("GET", "/health/ready")
        if status == 200:
            break
    except OSError:
        pass
    time.sleep(1)
status, body = call("GET", "/health/ready")
expect(status, 200, "health/ready", body)
address = f"smoke+{uuid.uuid4().hex[:8]}@smoke.test"
status, auth = call(
    "POST",
    "/v1/auth/signup",
    {
        "user": {"name": "Smoke", "email": address, "password": "Senha@Forte2026", "acceptTerms": True},
        "company": {"cnpj": cnpj(), "legalName": "Smoke LTDA", "tradeName": "Smoke"},
    },
)
expect(status, 201, "signup", auth)
token = auth["accessToken"]
status, body = call("GET", "/v1/auth/me", token=token)
expect(status, 200, "me", body)
status, body = call("POST", "/v1/colors", {"name": "Azul"}, token)
expect(status, 201, "a record", body)
status, body = call("GET", "/v1/billing/subscription", token=token)
expect(status, 200, "the trial", body)
status, body = call("GET", "/v1/platform/companies", token=token)
expect(status, 401, "the platform refuses a company token", body)
status, body = call("GET", "/v1/nothing")
expect(status, 404, "not found", body)
print("smoke ok")
