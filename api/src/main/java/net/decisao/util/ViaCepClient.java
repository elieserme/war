package net.decisao.util;

import org.eclipse.microprofile.rest.client.inject.RegisterRestClient;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;

// ViaCEP (https://viacep.com.br): the CEP when BrasilAPI is unavailable
@RegisterRestClient(configKey = "viacep")
public interface ViaCepClient {

    // An unknown CEP answers 200 with "erro": "true"
    @RegisterForReflection
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Cep(String cep, String logradouro, String bairro, String localidade, String uf, String ibge,
            String erro) {
    }

    @GET
    @Path("/ws/{cep}/json/")
    Cep cep(@PathParam("cep") String cep);
}
