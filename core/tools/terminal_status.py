"""Compare SP65 receipts without submitting a document or modifying the queue."""
import http.client
import json
import os
import re


def protocol(value):
    return bool(re.fullmatch(r"[0-9]{15}(?:[0-9]{2})?", value or ""))


def lookup(args, doc, key):
    if os.environ.get("DOTNET_ENVIRONMENT") != "Development" or os.environ.get("FISCAL_SIMULATOR") != "true":
        raise ValueError("Development simulator required")
    secret = os.environ["FISCAL_WORKER_SECRET"].strip()
    if not secret:
        raise ValueError("Simulator secret")
    connection = http.client.HTTPConnection("127.0.0.1", args.simulator_port, timeout=10)
    try:
        job = dict(tenantId=args.tenant, companyId=args.company, storeId=args.store,
                   documentId=doc.id, accessKey=key, digest=doc.digest, document=None)
        connection.request("POST", "/internal/nfce/simulation", json.dumps(job),
                           {"Content-Type": "application/json", "X-Fiscal-Worker-Secret": secret})
        response = connection.getresponse()
        if response.status != 200:
            raise ValueError("Simulator unavailable")
        reply = json.loads(response.read())
        if (reply["documentId"], reply["accessKey"], reply["digest"]) != (doc.id, key, doc.digest):
            raise ValueError("Simulator identity")
        return reply
    finally:
        connection.close()


def differences(doc, row, args):
    if not row["dispatch"]:
        yield "dispatch_missing"
        return
    key = row["accessKey"]
    if (doc.key and doc.key != key) or row["dispatchDigest"] != doc.digest:
        yield "dispatch_mismatch"
        return
    status = "cancelled" if row["cancelStatus"] == "cancelled" else row["dispatch"]
    auth, cancel = row["protocol"], row["cancelProtocol"]
    if status in ("authorized", "cancelled") and doc.status not in ("authorized", "cancelling", "cancelled"):
        yield "terminal_status_missing" if not doc.status else "terminal_status_mismatch"
    if status in ("authorized", "cancelled") and not protocol(auth):
        yield "authorization_invalid"
    if status == "cancelled" and not protocol(cancel):
        yield "cancellation_invalid"
    if doc.status in ("authorized", "cancelled", "cancelling"):
        if not protocol(doc.authorization) or auth != doc.authorization or row["dispatch"] != "authorized":
            yield "authorization_mismatch"
        if doc.status == "cancelled":
            if not protocol(doc.cancellation) or cancel != doc.cancellation or status != "cancelled":
                yield "cancellation_mismatch"
        elif status == "cancelled" or (doc.status == "cancelling") != (row["cancelStatus"] in ("pending", "lookup")):
            yield "cancellation_mismatch"
    # Matching pending snapshots cannot prove that the authority never received the XML.
    if not (args and args.simulator_port):
        if status in ("pending", "lookup"):
            yield "dispatch_lookup_required"
        elif status == "review":
            yield "dispatch_review"
        return
    reply = lookup(args, doc, key)
    if reply["code"] == "217":
        yield "simulator_unknown"
    elif reply["code"] not in ("100", "101"):
        raise ValueError("Unexpected simulator response")
    else:
        if not protocol(reply.get("protocol")) or auth != reply["protocol"] or row["dispatch"] != "authorized":
            yield "simulator_authorization_mismatch"
        if reply["code"] == "101":
            if not protocol(reply.get("cancelProtocol")) or cancel != reply["cancelProtocol"] or status != "cancelled":
                yield "simulator_cancellation_mismatch"
        elif status == "cancelled":
            yield "simulator_cancellation_mismatch"
