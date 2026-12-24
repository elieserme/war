"""Compare authenticated trash reads on two local Core builds sharing one disposable database."""
import json
import secrets
import statistics
import subprocess
from http.client import HTTPConnection
from time import perf_counter


def main():
    clients = {name: HTTPConnection("127.0.0.1", port, timeout=30)
               for name, port in (("baseline", 18426), ("candidate", 18425))}
    headers = {"Content-Type": "application/json"}
    body = dict(user=dict(name="Benchmark", email="trash@example.test",
                          password=secrets.token_hex(16) + "Aa1!", acceptTerms=True),
                company=dict(cnpj="12345678000195", legalName="Benchmark LTDA", tradeName="Benchmark"))
    clients["candidate"].request("POST", "/v1/auth/signup", json.dumps(body), headers)
    response = clients["candidate"].getresponse()
    assert response.status == 201, response.status
    headers["Authorization"] = "Bearer " + json.loads(response.read())["accessToken"]
    subprocess.run(["psql", "-Xq", "-v", "ON_ERROR_STOP=1"], check=True, text=True, input="""
        begin;
        with inserted as (
            insert into audit_revision(company_uuid, "timestamp")
            select public.core_company('12345678000195'), 1700000000000+n
            from generate_series(1,50000) n order by n
            returning company_uuid, id, "timestamp" - 1700000000000 as n
        )
        insert into audit_record(company_uuid, revision_id, entity_type, entity_id, rev_type, data)
        select company_uuid, id, 'Brand', md5(p::text)::uuid,
               case when n<=10000 then 0
                    when n between 30001 and 40000 and p%20=10 then 2
                    when n>40000 and p%20=0 then 2
                    when n>40000 and p%20=10 then 0 else 1 end,
               jsonb_build_object('id',md5(p::text)::uuid,'name','BRAND '||p,'models','[]'::jsonb)
        from inserted cross join lateral (select (n-1)%10000+1 as p) ids;
        commit;
        analyze audit_revision;
        analyze audit_record;
    """)
    for page in (0, 24, 25):
        path = f"/v1/brands/trash?page={page}&size=20"
        times = {name: [] for name in clients}
        expected = None
        for i in range(24):
            for name in (clients if i % 2 == 0 else reversed(clients)):
                client = clients[name]
                start = perf_counter()
                client.request("GET", path, headers=headers)
                response = client.getresponse()
                payload = response.read()
                elapsed = 1000 * (perf_counter() - start)
                assert response.status == 200, response.status
                assert response.getheader("X-Total-Count") == "500"
                assert len(json.loads(payload)) == (20 if page < 25 else 0)
                result = (payload, response.getheader("Link", "").replace(str(client.port), "PORT"))
                if expected is None:
                    expected = result
                assert result == expected, (name, page)
                if i >= 4:
                    times[name].append(round(elapsed, 3))
        for name, samples in times.items():
            print(json.dumps(dict(variant=name, page=page, p50_ms=statistics.median(samples),
                                  p95_ms=sorted(samples)[18], ms=samples)), flush=True)
    for client in clients.values():
        client.close()


if __name__ == "__main__":
    main()
