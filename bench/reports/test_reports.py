import json
import unittest
from datetime import date

from run import TYPES, cases
from summary import summary


class ReportsTest(unittest.TestCase):
    def setUp(self):
        self.cases = list(cases(date(2026, 12, 23), "session", "count"))

    def test_periods_and_required_parameters(self):
        self.assertEqual(34, len(self.cases))
        by_key = {(name, days): params for name, days, params in self.cases}
        self.assertEqual(34, len(by_key))
        self.assertEqual({"sessionId": "session"}, by_key["cash-session", 0])
        self.assertEqual({"countId": "count"}, by_key["inventory-count-sheet", 0])
        self.assertEqual({"kind": "payable"}, by_key["aging", 0])
        for name, days, params in self.cases:
            if days:
                self.assertIn(days, (30, 90, 365))
                self.assertEqual(days, (params["dateTo"] - params["dateFrom"]).days + 1)
            else:
                self.assertNotIn("dateFrom", params)
            if name == "financial-titles":
                self.assertEqual("payable", params["kind"])

    def test_summary_requires_complete_unique_results(self):
        lines = [json.dumps(dict(report=name, days=days, format=fmt, clients=n,
                                 samples=20 if fmt == "pdf" else 80, rows=42,
                                 p50_ms=1, p95_ms=n, rps=20, rss_end_mib=12, bytes=300))
                 for name, days, _ in self.cases for fmt in TYPES for n in (1, 4)]
        self.assertEqual(204, len(lines))
        self.assertIn("| sales-orders | 365 | 42 | 1,00 / 4,00 |", summary(lines))
        for invalid in (lines[:-1], lines + lines[:1], []):
            with self.assertRaises(ValueError):
                summary(invalid)


if __name__ == "__main__":
    unittest.main()
