"""/v1/utils (docs/04 §13) against fakes of BrasilAPI, ViaCEP and IBGE, and /v1/enums; ported from the
Go API's util_test.go"""

import json

import pytest
from django.core.cache import cache

from core import lookups
from tests.conftest import find


class Services:
    """BrasilAPI, ViaCEP and IBGE as the tests see them"""

    def __init__(self):
        self.cnpj_calls = 0

    def __call__(self, url: str):
        path = url.split("://", 1)[1].split("/", 1)[1]
        if path.startswith("brasilapi/cep/v2/"):
            match path.rsplit("/", 1)[1]:
                case "01310100":
                    return 200, json.dumps(
                        {
                            "cep": "01310100",
                            "state": "SP",
                            "city": "São Paulo",
                            "neighborhood": "Bela Vista",
                            "street": "Avenida Paulista",
                            "ibge": {"city": "3550308"},
                        }
                    ).encode()
                case "99999999":
                    return 502, b""
            return 404, b""
        if path.startswith("viacep/ws/"):
            if "99999999" in path:
                body = {
                    "cep": "99999-999",
                    "logradouro": "Rua do Fallback",
                    "bairro": "Centro",
                    "localidade": "Curitiba",
                    "uf": "PR",
                    "ibge": "4106902",
                }
                return 200, json.dumps(body).encode()
            return 200, b'{"erro": "true"}'
        if path.startswith("brasilapi/cnpj/v1/"):
            self.cnpj_calls += 1
            number = path.rsplit("/", 1)[1]
            if number != "19131243000197":
                return 404, b""
            body = {
                "cnpj": number,
                "razao_social": "EMPRESA TESTE LTDA",
                "nome_fantasia": "TESTE",
                "descricao_situacao_cadastral": "ATIVA",
                "data_inicio_atividade": "2013-10-03",
                "cnae_fiscal": 9430800,
                "cnae_fiscal_descricao": "Atividades de associações",
                "ddd_telefone_1": "1123456789",
                "cep": "01311902",
                "descricao_tipo_de_logradouro": "AVENIDA",
                "logradouro": "PAULISTA",
                "numero": "37",
                "complemento": "ANDAR 4",
                "bairro": "BELA VISTA",
                "municipio": "SAO PAULO",
                "codigo_municipio_ibge": 3550308,
                "uf": "SP",
            }
            return 200, json.dumps(body).encode()
        if path == "brasilapi/banks/v1":
            return 200, json.dumps(
                [
                    {"ispb": "00360305", "name": "CAIXA ECONOMICA FEDERAL", "code": 104, "fullName": "Caixa Econômica"},
                    {"ispb": "00000000", "name": "BCO DO BRASIL S.A.", "code": 1, "fullName": "Banco do Brasil S.A."},
                    {"ispb": "12345678", "name": "SEM CODIGO", "fullName": "Sem código COMPE"},
                ]
            ).encode()
        if path.startswith("ibge/api/v1/localidades/estados/"):
            return 200, json.dumps(
                [{"id": 1200401, "nome": "Rio Branco"}, {"id": 1200013, "nome": "Acrelândia"}]
            ).encode()
        return 404, b""


@pytest.fixture
def services(settings, monkeypatch) -> Services:
    fake = Services()
    settings.BRASILAPI_URL = "http://stubs/brasilapi"
    settings.VIACEP_URL = "http://stubs/viacep"
    settings.IBGE_URL = "http://stubs/ibge"
    settings.EXTERNAL_LOOKUPS_ENABLED = True
    monkeypatch.setattr(lookups, "fetch", fake)
    cache.clear()
    return fake


def test_the_cep_is_looked_up_with_a_fallback(api, services):
    cep = api.get("/v1/utils/cep/01310-100").expect(200)
    assert cep == {
        "zipCode": "01310100",
        "street": "Avenida Paulista",
        "district": "Bela Vista",
        "city": "São Paulo",
        "cityIbgeCode": "3550308",
        "state": "SP",
    }
    # BrasilAPI fails: ViaCEP answers
    cep = api.get("/v1/utils/cep/99999999").expect(200)
    assert (cep["zipCode"], cep["city"], cep["cityIbgeCode"]) == ("99999999", "Curitiba", "4106902")
    api.get("/v1/utils/cep/00000000").problem(404, "not_found")
    assert api.get("/v1/utils/cep/123").expect(422)["errors"]["cep"][0] == "CEP deve ter 8 dígitos."


def test_the_cnpj_is_looked_up_and_cached(api, services):
    for _ in range(2):
        cnpj = api.get("/v1/utils/cnpj/19131243000197").expect(200)
        assert (cnpj["legalName"], cnpj["tradeName"], cnpj["status"]) == ("EMPRESA TESTE LTDA", "TESTE", "ATIVA")
        assert (cnpj["openedAt"], cnpj["cnae"]["code"], cnpj["phone"]) == ("2013-10-03", "9430800", "1123456789")
        assert (cnpj["address"]["street"], cnpj["address"]["cityIbgeCode"]) == ("AVENIDA PAULISTA", "3550308")
    assert services.cnpj_calls == 1
    api.get("/v1/utils/cnpj/11222333000181").expect(404)
    api.get("/v1/utils/cnpj/11111111111111").expect(422)


def test_cities_and_banks_need_a_session(api, services):
    api.get("/v1/utils/banks").expect(401)
    api.get("/v1/utils/ibge/cities?state=AC").expect(401)
    owner = api.signup("Loja A")
    cities = api.get("/v1/utils/ibge/cities?state=ac", owner).expect(200)
    assert [c["name"] for c in cities] == ["Acrelândia", "Rio Branco"]
    assert cities[1]["ibgeCode"] == "1200401"
    api.get("/v1/utils/ibge/cities?state=XX", owner).expect(422)
    assert [b["code"] for b in api.get("/v1/utils/banks", owner).expect(200)] == ["001", "104"]


def test_lookups_can_be_off(api, services, settings):
    settings.EXTERNAL_LOOKUPS_ENABLED = False
    api.get("/v1/utils/cep/01310100").problem(503, "lookups_disabled")


def test_enums_have_labels(api):
    api.get("/v1/enums").expect(401)
    owner = api.signup("Loja A")
    enums = api.get("/v1/enums", owner).expect(200)
    assert isinstance(enums["paymentMethodKind"], list)
    assert find(enums["personType"], "value", "individual")["label"] == "Pessoa física"
    assert len(enums["state"]) == 27
