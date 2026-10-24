package net.decisao.util;

import java.util.List;

import org.eclipse.microprofile.rest.client.inject.RegisterRestClient;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;

// IBGE localities API (https://servicodados.ibge.gov.br/api/docs/localidades)
@RegisterRestClient(configKey = "ibge")
public interface IbgeClient {

    @RegisterForReflection
    @JsonIgnoreProperties(ignoreUnknown = true)
    record City(Long id, String nome) {
    }

    @GET
    @Path("/api/v1/localidades/estados/{state}/municipios")
    List<City> cities(@PathParam("state") String state);
}
