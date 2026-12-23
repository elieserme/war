"""Compare a closed terminal snapshot with a restored Core, without sending operations."""
import argparse
import hashlib
import http.client
import json
import sqlite3
import subprocess
import sys
from contextlib import closing
from dataclasses import dataclass, replace
from decimal import Decimal, InvalidOperation
from pathlib import Path
from uuid import UUID

from terminal_status import differences


def uid(value):
    return str(UUID(value))


@dataclass(frozen=True)
class Document:
    id: str
    digest: str
    series: str | None
    terminal: str | None
    number: int | None
    key: str | None = None
    status: str | None = None
    authorization: str | None = None
    cancellation: str | None = None


def read_terminal(path, store, profile):
    for suffix in ("-wal", "-journal"):
        if Path(str(path) + suffix).exists():
            raise ValueError("Snapshot required")
    sales, documents = {}, {}

    def record(sale, doc, digest, note=None, series=None):
        sale = uid(sale)
        if len(digest) != 64 or len(bytes.fromhex(digest)) != 32:
            raise ValueError("Digest")
        if note:
            actual = hashlib.sha256(note["signedXml"].encode()).hexdigest().upper()
            if (actual != digest or uid(note["id"]) != uid(doc) or uid(note["saleId"]) != sale):
                raise ValueError("Archive")
            series = note["seriesId"]
        value = Document(uid(doc), digest, uid(series) if series else None,
                         uid(note["terminalId"]) if note else None, note["number"] if note else None)
        if documents.setdefault(sale, value) != value:
            raise ValueError("Conflicting local documents")
        sales.setdefault(sale, None)

    with closing(sqlite3.connect(path.resolve().as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
        db.execute("pragma trusted_schema=off")
        db.execute("pragma query_only=on")
        if db.execute("pragma quick_check").fetchall() != [("ok",)]:
            raise ValueError("SQLite")
        for sale, body in db.execute("""
            select entity_id, body from outbox where kind='sales_order' and status='sent'
        """):
            order = json.loads(body)
            if uid(order["storeId"]) == store:
                if uid(order["id"]) != uid(sale):
                    raise ValueError("Sale")
                sales[uid(sale)] = None
        for sale, body in db.execute("""
            select id, json from sales_order where store_id=? and status='completed'
        """, (store,)):
            order = json.loads(body)
            if not order.get("provisional"):
                sales[uid(sale)] = Decimal(str(order["total"]))
        if profile == "mobile":
            # Mobile outbox has an explicit HTTP path and method.
            db.execute("select method, path from outbox limit 0")
            for key, raw in db.execute("select key, value from meta where key glob 'sp65-doc:*'"):
                job = json.loads(raw)
                if uid(job["store"]) == store and job["handedOff"]:
                    if key != "sp65-doc:" + job["saleId"] or bool(job.get("note")) == bool(job.get("normal")):
                        raise ValueError("Archive key")
                    record(job["saleId"], job["id"], job["digest"], job.get("note"),
                           job.get("normal", {}).get("seriesId"))
        else:
            if db.execute("select 1 from sqlite_master where type='table' and name='nfce_archive'").fetchone():
                for sale, raw, digest, series, terminal, number in db.execute("""
                    select sale, note, digest, series, terminal, number from nfce_archive
                    where store=? and handed_off=1
                """, (store,)):
                    note = json.loads(raw)
                    if (note["seriesId"], note["terminalId"], note["number"]) != (series, terminal, number):
                        raise ValueError("Archive identity")
                    record(sale, note["id"], digest, note)
            for sale, raw in db.execute("select sale_id, json from fiscal_document"):
                doc = json.loads(raw)
                if doc.get("nextStore") == store and not doc.get("contingency"):
                    record(sale, doc["id"], doc["digest"])
        for sale, evidence in documents.items():
            if profile == "mobile":
                result = db.execute("select value from meta where key=?", ("nfce:" + sale,)).fetchone()
            else:
                result = db.execute("select json from fiscal_document where sale_id=? and id=?",
                                    (sale, evidence.id)).fetchone()
            if result:
                state = json.loads(result[0])
                if state["id"] != evidence.id or state["sourceId"] != sale or state["digest"] != evidence.digest:
                    raise ValueError("Local dispatch")
                auth = state.get("protocol")
                if profile == "desktop" and not auth and state.get("status") == "authorized":
                    # Older desktop versions only retained the protocol in the printed receipt.
                    lines = [line[10:] for line in state.get("receipt", []) if line.startswith("Protocolo ")]
                    if len(lines) == 1:
                        auth = lines[0]
                documents[sale] = replace(evidence, key=state.get("accessKey"), status=state.get("status"),
                                          authorization=auth, cancellation=state.get("cancelProtocol"))
        for sale, body in db.execute("select entity_id, body from outbox where kind='nfce' and status='sent'"):
            request = json.loads(body or "{}")
            if uid(sale) in sales and ("sp65" in request or "nextStore" in request):
                document = documents.get(uid(sale))
                if not document or request.get("sp65", document.id) != document.id:
                    raise ValueError("Missing local confirmation")
    if not sales:
        raise ValueError("No evidence for store")
    return sales, documents


# Only normalized UUIDs enter psql variables. Fetch the requested IDs in one read-only snapshot.
QUERY = """
begin isolation level repeatable read read only;
set local statement_timeout = '60s';
with scope as (
    select tenant_id, company_uuid, id as store_id from public.store
    where tenant_id = :'tenant'::uuid and company_uuid = :'company'::uuid
      and id = :'store'::uuid and deleted_at is null
)
select json_build_object('sale', k.id, 'status', s.status, 'total', s.total::text,
    'doc', n.id, 'digest', coalesce(n.digest, a.digest), 'series', n.series_id,
    'terminal', n.terminal_id, 'number', n.number,
    'dispatch', d.status, 'accessKey', d.access_key, 'dispatchDigest', d.digest,
    'protocol', d.protocol, 'cancelStatus', d.cancel_status, 'cancelProtocol', d.cancel_protocol)
from scope b cross join unnest(:'ids'::uuid[]) k(id)
left join public.sales_order s on (s.tenant_id,s.company_uuid,s.store_id,s.id)
    = (b.tenant_id,b.company_uuid,b.store_id,k.id) and s.deleted_at is null
left join public.nfce_contingency n on (n.tenant_id,n.company_uuid,n.store_id,n.sale_id)
    = (b.tenant_id,b.company_uuid,b.store_id,k.id) and n.deleted_at is null
left join public.nfce_signature a on (a.tenant_id,a.company_uuid,a.store_id,a.document_id)
    = (b.tenant_id,b.company_uuid,b.store_id,n.id) and a.deleted_at is null
left join public.nfce_dispatch d on (d.tenant_id,d.company_uuid,d.store_id,d.document_id,d.sale_id)
    = (b.tenant_id,b.company_uuid,b.store_id,n.id,k.id) and d.deleted_at is null;
commit;
"""


def restored(args, sales):
    ids = ",".join(uid(s) for s in sales)
    result = subprocess.run(
        ["psql", "-XqAtw", "-v", "ON_ERROR_STOP=1", "-v", "tenant=" + args.tenant,
         "-v", "company=" + args.company, "-v", "store=" + args.store],
        input="\\set ids '{" + ids + "}'\n" + QUERY, text=True, capture_output=True, check=True)
    rows = [json.loads(line) for line in result.stdout.splitlines()]
    if len(rows) != len(sales) or {r["sale"] for r in rows} != set(sales):
        raise ValueError("Incomplete scope")
    return rows


def compare(sales, documents, rows, args=None):
    for row in rows:
        sale = row["sale"]
        if row["status"] is None:
            yield {"saleId": sale, "issue": "sale_missing"}
        elif row["status"] != "completed" or (
                sales[sale] is not None and Decimal(row["total"]) != sales[sale]):
            yield {"saleId": sale, "issue": "sale_mismatch"}
        doc = documents.get(sale)
        if doc and (doc.id != row["doc"] or doc.digest != row["digest"]
                    or doc.terminal != row["terminal"]
                    or doc.series is not None and doc.series != row["series"]
                    or doc.number is not None and doc.number != row["number"]):
            yield {"saleId": sale, "documentId": doc.id,
                   "issue": "nfce_missing" if not row["doc"] else "nfce_mismatch"}
        elif doc:
            for issue in differences(doc, row, args):
                yield {"saleId": sale, "documentId": doc.id, "issue": issue}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=["desktop", "mobile"])
    parser.add_argument("snapshot", type=Path)
    for key in ("tenant", "company", "store"):
        parser.add_argument("--" + key, type=uid, required=True)
    parser.add_argument("--simulator-port", type=int, help="Development simulator on 127.0.0.1")
    args = parser.parse_args()
    if args.simulator_port is not None and not 1 <= args.simulator_port <= 65535:
        parser.error("Invalid port")
    try:
        sales, documents = read_terminal(args.snapshot, args.store, args.profile)
        issues = list(compare(sales, documents, restored(args, sales), args))
    except (sqlite3.Error, OSError, ValueError, TypeError, AttributeError, KeyError,
            InvalidOperation, http.client.HTTPException, subprocess.CalledProcessError):
        print("Conferência inconclusiva. Verifique a cópia, o escopo e o acesso ao PostgreSQL.", file=sys.stderr)
        return 2
    print(json.dumps({"sales": len(sales), "documents": len(documents), "issues": issues}))
    return int(bool(issues))


if __name__ == "__main__":
    sys.exit(main())
