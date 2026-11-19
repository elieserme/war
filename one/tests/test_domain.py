"""The API answers only by its domains (API_DOMAIN): another Host is 403, from e2e/domain_test.go"""

import pytest

from config.settings import env
from tests.conftest import PASSWORD


def test_only_the_domain_of_the_api_is_answered(api, settings):
    settings.API_DOMAIN = ["api.decisao.test", "api2.decisao.test"]
    # The test client calls testserver: refused, with the problem and its request id
    api.send("GET", "/v1/colors", headers={"X-Request-Id": "dominio-1"}).problem(403, "forbidden_host")
    api.post("/v1/auth/signin", {"email": "x@e2e.test", "password": PASSWORD}).problem(403, "forbidden_host")
    api.get("/nada").problem(403, "forbidden_host")
    # The domains, with a port, in any case and with the final dot, pass
    for host in (
        "api.decisao.test",
        "api.decisao.test:8443",
        "API.DECISAO.TEST",
        "api2.decisao.test.",
        "api2.decisao.test:443",
    ):
        api.send("GET", "/v1/colors", headers={"Host": host}).problem(401, "unauthorized")
    # A subdomain, a suffix or the IP are not the domain
    for host in ("x.api.decisao.test", "api.decisao.test.evil.com", "decisao.test", "127.0.0.1"):
        api.send("GET", "/v1/colors", headers={"Host": host}).problem(403, "forbidden_host")
    # The health checks answer any host: the healthcheck of the container calls localhost
    api.get("/health/live").expect(200)
    api.get("/health/ready").expect(200)
    api.get("/health").expect(200)
    # A preflight of CORS from another host is refused too
    api.send("OPTIONS", "/v1/colors", headers={"Origin": "https://app.decisao.net"}).expect(403)


def test_without_domains_any_host_is_answered(api):
    api.send("GET", "/v1/colors", headers={"Host": "qualquer.exemplo"}).problem(401, "unauthorized")


@pytest.mark.parametrize("value", ["https://api.decisao.net", "api.decisao.net:443", "api.decisao.net/v1"])
def test_the_domains_are_host_names(value):
    from config.settings import api_domains

    with pytest.raises(ValueError, match="API_DOMAIN"):
        api_domains(value)
    assert env  # the settings module reads the environment
