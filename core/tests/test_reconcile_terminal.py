import hashlib
import json
import sqlite3
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import reconcile_terminal as audit


class Reconciliation(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = Path(folder.name) / "copy.db"
        self.store, self.sale, self.doc, self.series, self.terminal = [str(uuid4()) for _ in range(5)]
        self.note = dict(id=self.doc, saleId=self.sale, seriesId=self.series, terminalId=self.terminal,
                         number=7, signedXml="<synthetic/>")
        self.digest = hashlib.sha256(b"<synthetic/>").hexdigest().upper()
        self.remote = dict(sale=self.sale, doc=self.doc, digest=self.digest, series=self.series,
                           terminal=self.terminal, number=7, status="completed", total="10.00",
                           dispatch="pending", dispatchDigest=self.digest, accessKey="3"*44,
                           protocol=None, cancelProtocol=None, cancelStatus=None)
        db = sqlite3.connect(self.path)
        db.executescript("""
            create table outbox(kind,entity_id,status,body,method,path);
            create table sales_order(id,store_id,status,json);
            create table meta(key,value);
            create table nfce_archive(store,sale,series,terminal,number,note,digest,handed_off);
            create table fiscal_document(sale_id,json,id);
        """)
        for store, sale, status in [(self.store, self.sale, "sent"), (str(uuid4()), str(uuid4()), "sent"),
                                    (self.store, str(uuid4()), "pending"), (self.store, str(uuid4()), "conflict")]:
            db.execute("insert into outbox values('sales_order',?,?,?,null,null)",
                       (sale, status, json.dumps(dict(id=sale, storeId=store))))
        for provisional in (True, False):
            db.execute("insert into sales_order values(?,?,'completed',?)",
                       (str(uuid4()) if provisional else self.sale, self.store,
                        json.dumps(dict(provisional=provisional, total="10.00"))))
        db.execute("insert into nfce_archive values(?,?,?,?,?,?,?,1)",
                   (self.store, self.sale, self.series, self.terminal, 7, json.dumps(self.note), self.digest))
        job = dict(store=self.store, saleId=self.sale, id=self.doc, handedOff=True, note=self.note, digest=self.digest)
        db.execute("insert into meta values(?,?)", ("sp65-doc:" + self.sale, json.dumps(job)))
        db.execute("insert into meta values(?,?)", ("sp65-doc:pending", json.dumps(dict(job, handedOff=False))))
        db.commit()
        db.close()

    def test_restore_and_repeat_do_not_change_either_queue_or_archive(self):
        before = self.path.read_bytes()
        for profile in ("desktop", "mobile"):
            sales, docs = audit.read_terminal(self.path, self.store, profile)
            self.assertEqual(list(sales), [self.sale])
            self.assertEqual(list(docs), [self.sale])
            for changes, expected in [
                ({}, ["dispatch_lookup_required"]), (dict(status=None, doc=None), ["sale_missing", "nfce_missing"]),
                (dict(doc=None), ["nfce_missing"]), (dict(status="cancelled"), ["sale_mismatch", "dispatch_lookup_required"]),
                (dict(total="9.99"), ["sale_mismatch", "dispatch_lookup_required"]), (dict(number=8), ["nfce_mismatch"]),
                (dict(terminal=str(uuid4())), ["nfce_mismatch"]), (dict(digest="0"*64), ["nfce_mismatch"]),
                (dict(doc=str(uuid4())), ["nfce_mismatch"]), (dict(series=str(uuid4())), ["nfce_mismatch"]),
            ]:
                issues = list(audit.compare(sales, docs, [dict(self.remote, **changes)]))
                self.assertEqual([i["issue"] for i in issues], expected)
                self.assertNotIn("synthetic", json.dumps(issues))
        self.assertEqual(before, self.path.read_bytes())

    def test_archive_survives_mirror_and_outbox_purge(self):
        db = sqlite3.connect(self.path)
        db.executescript("delete from sales_order; delete from outbox;")
        db.close()
        for profile in ("desktop", "mobile"):
            sales, docs = audit.read_terminal(self.path, self.store, profile)
            self.assertEqual(sales, {self.sale: None})
            self.assertEqual(docs[self.sale].digest, self.digest)

    def test_invalid_archive_or_unmatched_scope_is_inconclusive(self):
        db = sqlite3.connect(self.path)
        db.executescript("""update nfce_archive set note=replace(note,'synthetic','changed');
                            update meta set value=replace(value,'synthetic','changed');""")
        db.close()
        for profile in ("desktop", "mobile"):
            for store in (self.store, str(uuid4())):
                with self.assertRaises(ValueError):
                    audit.read_terminal(self.path, store, profile)

    def test_central_signature_and_missing_local_confirmation(self):
        db = sqlite3.connect(self.path)
        db.execute("delete from nfce_archive")
        job = dict(store=self.store, saleId=self.sale, id=self.doc, handedOff=True,
                   normal=dict(seriesId=self.series), digest=self.digest)
        db.execute("update meta set value=? where key=?", (json.dumps(job), "sp65-doc:" + self.sale))
        db.execute("insert into fiscal_document values(?,?,?)",
                   (self.sale, json.dumps(dict(id=self.doc, nextStore=self.store, digest=self.digest, sourceId=self.sale)), self.doc))
        db.execute("insert into outbox values('nfce',?,'sent',?,null,null)",
                   (self.sale, json.dumps(dict(sp65=self.doc))))
        db.commit()
        db.close()
        for profile in ("desktop", "mobile"):
            sales, docs = audit.read_terminal(self.path, self.store, profile)
            self.assertEqual([i["issue"] for i in audit.compare(sales, docs, [dict(self.remote, terminal=None)])],
                             ["dispatch_lookup_required"])
        db = sqlite3.connect(self.path)
        db.executescript("delete from fiscal_document; delete from meta;")
        db.close()
        for profile in ("desktop", "mobile"):
            with self.assertRaises(ValueError):
                audit.read_terminal(self.path, self.store, profile)

    def test_recovered_queue_against_both_terminal_receipts_and_authority(self):
        auth, cancel = "1"*15, "2"*17
        state = dict(id=self.doc, sourceId=self.sale, digest=self.digest, accessKey="3"*44,
                     status="cancelled", protocol=auth, cancelProtocol=cancel, nextStore=self.store, contingency=True)
        db = sqlite3.connect(self.path)
        db.execute("insert into fiscal_document values(?,?,?)", (self.sale, json.dumps(state), self.doc))
        db.execute("insert into meta values(?,?)", ("nfce:" + self.sale, json.dumps(state)))
        db.commit()
        db.close()
        accepted = dict(self.remote, dispatch="authorized", protocol=auth)
        cancelled = dict(accepted, cancelStatus="cancelled", cancelProtocol=cancel)
        for profile in ("desktop", "mobile"):
            sales, docs = audit.read_terminal(self.path, self.store, profile)
            args = SimpleNamespace(simulator_port=18139)
            with patch("terminal_status.lookup", return_value=dict(code="101", protocol=auth, cancelProtocol=cancel)):
                for row, expected in [
                    (dict(self.remote, dispatch=None), ["dispatch_missing"]),
                    (dict(self.remote, accessKey="4"*44), ["dispatch_mismatch"]),
                    (self.remote, ["authorization_mismatch", "cancellation_mismatch",
                                   "simulator_authorization_mismatch", "simulator_cancellation_mismatch"]),
                    (accepted, ["cancellation_mismatch", "simulator_cancellation_mismatch"]),
                    (dict(cancelled, protocol="5"*15), ["authorization_mismatch", "simulator_authorization_mismatch"]),
                    (cancelled, []),
                ]:
                    result = list(audit.compare(sales, docs, [row], args))
                    self.assertEqual([item["issue"] for item in result], expected)
                    self.assertNotIn(auth, json.dumps(result))
                    self.assertNotIn(cancel, json.dumps(result))

    def test_legacy_desktop_receipt_and_absent_terminal_status(self):
        protocol = "3"*15
        state = dict(id=self.doc, sourceId=self.sale, digest=self.digest, accessKey="3"*44,
                     status="authorized", receipt=["Protocolo " + protocol], nextStore=self.store, contingency=True)
        db = sqlite3.connect(self.path)
        db.execute("insert into fiscal_document values(?,?,?)", (self.sale, json.dumps(state), self.doc))
        db.commit()
        db.close()
        authorized = dict(self.remote, dispatch="authorized", protocol=protocol)
        sales, docs = audit.read_terminal(self.path, self.store, "desktop")
        self.assertEqual(list(audit.compare(sales, docs, [authorized])), [])
        sales, docs = audit.read_terminal(self.path, self.store, "mobile")
        self.assertEqual([i["issue"] for i in audit.compare(sales, docs, [authorized])], ["terminal_status_missing"])

    def test_pending_is_not_evidence_of_non_delivery(self):
        for profile in ("desktop", "mobile"):
            sales, docs = audit.read_terminal(self.path, self.store, profile)
            for status in ("pending", "lookup", "review"):
                row = dict(self.remote, dispatch=status)
                result = list(audit.compare(sales, docs, [row]))
                expected = "dispatch_review" if status == "review" else "dispatch_lookup_required"
                self.assertEqual([i["issue"] for i in result], [expected])
                args = SimpleNamespace(simulator_port=18139)
                with patch("terminal_status.lookup", return_value=dict(code="217")):
                    result = list(audit.compare(sales, docs, [row], args))
                    self.assertEqual([i["issue"] for i in result], ["simulator_unknown"])

    def test_simulator_query_cannot_submit_or_cancel(self):
        import terminal_status
        args = SimpleNamespace(simulator_port=18139, tenant=str(uuid4()), company=str(uuid4()), store=self.store)
        doc = audit.read_terminal(self.path, self.store, "mobile")[1][self.sale]
        with patch.dict("os.environ", {"DOTNET_ENVIRONMENT": "Development", "FISCAL_SIMULATOR": "true",
                                       "FISCAL_WORKER_SECRET": "synthetic"}), patch("http.client.HTTPConnection") as http:
            response = http.return_value.getresponse.return_value
            response.status = 200
            response.read.return_value = json.dumps(dict(code="217", documentId=self.doc,
                                                         accessKey="3"*44, digest=self.digest))
            self.assertEqual(terminal_status.lookup(args, doc, "3"*44)["code"], "217")
            method, path, body, _ = http.return_value.request.call_args.args
            self.assertEqual((method, path), ("POST", "/internal/nfce/simulation"))
            self.assertIsNone(json.loads(body)["document"])
            with self.assertRaises(ValueError):
                terminal_status.lookup(args, doc, "5"*44)

    def test_partial_server_result_is_inconclusive(self):
        args = SimpleNamespace(tenant=str(uuid4()), company=str(uuid4()), store=self.store)
        with patch.object(audit.subprocess, "run", return_value=SimpleNamespace(stdout="")):
            with self.assertRaises(ValueError):
                audit.restored(args, [self.sale])
