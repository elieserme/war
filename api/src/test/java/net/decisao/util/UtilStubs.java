package net.decisao.util;

import java.util.List;
import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;

import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.annotation.security.PermitAll;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

/**
 * BrasilAPI, ViaCEP and IBGE as the tests see them (%test URLs in application.properties):
 * known CEP 01310100, CEP 99999999 failing in BrasilAPI (ViaCEP answers), CEP 00000000
 * unknown, and the CNPJ 19131243000197.
 */
@Path("/stubs")
@PermitAll
@RunOnVirtualThread
@Produces(MediaType.APPLICATION_JSON)
public class UtilStubs {

    static final AtomicInteger CNPJ_CALLS = new AtomicInteger();

    @GET
    @Path("/brasilapi/cep/v2/{cep}")
    public Response brasilApiCep(@PathParam("cep") String cep) {
        return switch (cep) {
            case "01310100" -> Response.ok(Map.of("cep", "01310100", "state", "SP", "city", "São Paulo",
                    "neighborhood", "Bela Vista", "street", "Avenida Paulista", "ibge", Map.of("city", "3550308")))
                    .build();
            case "99999999" -> Response.status(502).build();
            default -> Response.status(404).entity(Map.of("message", "CEP não encontrado")).build();
        };
    }

    @GET
    @Path("/viacep/ws/{cep}/json/")
    public Map<String, String> viaCep(@PathParam("cep") String cep) {
        return "99999999".equals(cep)
                ? Map.of("cep", "99999-999", "logradouro", "Rua do Fallback", "bairro", "Centro",
                        "localidade", "Curitiba", "uf", "PR", "ibge", "4106902")
                : Map.of("erro", "true");
    }

    @GET
    @Path("/brasilapi/cnpj/v1/{cnpj}")
    public Response cnpj(@PathParam("cnpj") String cnpj) {
        CNPJ_CALLS.incrementAndGet();
        if (!"19131243000197".equals(cnpj)) {
            return Response.status(404).build();
        }
        return Response.ok(Map.ofEntries(Map.entry("cnpj", cnpj), Map.entry("razao_social", "EMPRESA TESTE LTDA"),
                Map.entry("nome_fantasia", "TESTE"), Map.entry("descricao_situacao_cadastral", "ATIVA"),
                Map.entry("data_inicio_atividade", "2013-10-03"), Map.entry("cnae_fiscal", 9430800),
                Map.entry("cnae_fiscal_descricao", "Atividades de associações"), Map.entry("ddd_telefone_1",
                        "1123456789"), Map.entry("cep", "01311902"), Map.entry("descricao_tipo_de_logradouro",
                                "AVENIDA"), Map.entry("logradouro", "PAULISTA"), Map.entry("numero", "37"),
                Map.entry("complemento", "ANDAR 4"), Map.entry("bairro", "BELA VISTA"),
                Map.entry("municipio", "SAO PAULO"), Map.entry("codigo_municipio_ibge", 3550308),
                Map.entry("uf", "SP"))).build();
    }

    @GET
    @Path("/brasilapi/banks/v1")
    public List<Map<String, Object>> banks() {
        return List.of(Map.of("ispb", "00360305", "name", "CAIXA ECONOMICA FEDERAL", "code", 104,
                "fullName", "Caixa Econômica Federal"),
                Map.of("ispb", "00000000", "name", "BCO DO BRASIL S.A.", "code", 1, "fullName", "Banco do Brasil S.A."),
                Map.of("ispb", "12345678", "name", "SEM CODIGO", "fullName", "Sem código COMPE"));
    }

    @GET
    @Path("/ibge/api/v1/localidades/estados/{state}/municipios")
    public List<Map<String, Object>> cities(@PathParam("state") String state) {
        return List.of(Map.of("id", 1200401, "nome", "Rio Branco"), Map.of("id", 1200013, "nome", "Acrelândia"));
    }
}
