"""Compare the audited client requests with the Core v1 contract."""

import json
import re
import unittest
from pathlib import Path

CORE = Path(__file__).resolve().parents[1]
CONTRACT = CORE / "src/Decisao.Core.Api/Infrastructure/Http/openapi.json"
REQUEST = re.compile(r"^\| `([A-Z]+) ([^`]+)` \| \w+ \|", re.MULTILINE)


def normalize(path):
    return re.sub(r"\{[^}]+\}", "{}", path).rstrip("/")


class ClientRoutes(unittest.TestCase):
    def test_audited_requests_have_a_matching_method_and_path(self):
        paths = json.loads(CONTRACT.read_text(encoding="utf-8"))["paths"]
        routes = {
            (method.upper(), normalize(path))
            for path, item in paths.items()
            for method in item
            if method in {"get", "post", "put", "delete", "patch", "head", "options", "trace"}
        }
        audited = set()
        for matrix in CORE.glob("AUDITORIA-*.md"):
            for method, path in REQUEST.findall(matrix.read_text(encoding="utf-8")):
                # The operational matrix abbreviates the establishment prefix as E.
                path = re.sub(r"^E(?=/|$)", "/fiscal/establishments/{storeId}", path)
                request = method, normalize("/v1" + path)
                self.assertNotIn(request, audited, f"Duplicate request in {matrix.name}: {request}")
                audited.add(request)
        self.assertGreaterEqual(len(audited), 313, "Check the audit table format and coverage")
        self.assertEqual(sorted(audited - routes), [])


if __name__ == "__main__":
    unittest.main()
