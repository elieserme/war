package net.decisao.util;

import java.util.List;

import org.eclipse.microprofile.rest.client.inject.RegisterRestClient;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;

// BrasilAPI (https://brasilapi.com.br): CEP, CNPJ and banks
@RegisterRestClient(configKey = "brasilapi")
public interface BrasilApiClient {

    @RegisterForReflection
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Cep(String cep, String state, String city, String neighborhood, String street, Ibge ibge) {
    }

    @RegisterForReflection
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Ibge(String city) {
    }

    @RegisterForReflection
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Cnpj(String cnpj,
            @JsonProperty("razao_social") String legalName,
            @JsonProperty("nome_fantasia") String tradeName,
            @JsonProperty("descricao_situacao_cadastral") String status,
            @JsonProperty("data_inicio_atividade") String openedAt,
            @JsonProperty("cnae_fiscal") Long cnaeCode,
            @JsonProperty("cnae_fiscal_descricao") String cnaeDescription,
            String email,
            @JsonProperty("ddd_telefone_1") String phone,
            String cep,
            @JsonProperty("descricao_tipo_de_logradouro") String streetType,
            String logradouro,
            String numero,
            String complemento,
            String bairro,
            String municipio,
            @JsonProperty("codigo_municipio_ibge") Long cityIbgeCode,
            String uf) {
    }

    @RegisterForReflection
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Bank(String ispb, String name, Integer code, String fullName) {
    }

    @GET
    @Path("/cep/v2/{cep}")
    Cep cep(@PathParam("cep") String cep);

    @GET
    @Path("/cnpj/v1/{cnpj}")
    Cnpj cnpj(@PathParam("cnpj") String cnpj);

    @GET
    @Path("/banks/v1")
    List<Bank> banks();
}
