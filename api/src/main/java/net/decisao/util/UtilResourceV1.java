package net.decisao.util;

import java.util.List;
import java.util.Locale;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.security.Authenticated;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.annotation.security.PermitAll;
import jakarta.inject.Inject;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.MediaType;
import net.decisao.auth.Cnpj;
import net.decisao.custom.CustomDocuments;
import net.decisao.custom.CustomProblem;

/**
 * Lookups of public data (04 §13). CEP and CNPJ are public, as the signup uses them
 * (rate limit at the CDN, 02 §8.3); cities and banks need a session.
 */
@Path("/v1/utils")
@Tag(name = "Utils (v1)", description = "CEP, CNPJ, cities and banks")
@RunOnVirtualThread
@Produces(MediaType.APPLICATION_JSON)
public class UtilResourceV1 {

    @Inject
    Lookups lookups;

    @GET
    @Path("/cep/{cep}")
    @PermitAll
    @Operation(summary = "CEP", description = "The address of a CEP, with or without punctuation")
    public Lookups.Address cep(@PathParam("cep") String cep) {
        String digits = CustomDocuments.digits(cep);
        if (!CustomDocuments.isValidZipCode(digits)) {
            throw CustomProblem.validation("cep", "CEP deve ter 8 dígitos.");
        }
        return lookups.cep(digits);
    }

    @GET
    @Path("/cnpj/{cnpj}")
    @PermitAll
    @Operation(summary = "CNPJ", description = "Legal name, trade name, address, CNAE and status of a CNPJ")
    public Lookups.CompanyData cnpj(@PathParam("cnpj") String cnpj) {
        String value = Cnpj.normalize(cnpj);
        if (!Cnpj.isValid(value)) {
            throw CustomProblem.validation("cnpj", "CNPJ inválido.");
        }
        return lookups.cnpj(value);
    }

    @GET
    @Path("/ibge/cities")
    @Authenticated
    @Operation(summary = "Cities", description = "The cities of a state with their IBGE code, by name")
    public List<Lookups.City> cities(@QueryParam("state") String state) {
        String uf = state == null ? null : state.trim().toUpperCase(Locale.ROOT);
        if (!CustomDocuments.isValidState(uf)) {
            throw CustomProblem.validation("state", "UF inválida.");
        }
        return lookups.cities(uf);
    }

    @GET
    @Path("/banks")
    @Authenticated
    @Operation(summary = "Banks", description = "Banks with their COMPE code, by code")
    public List<Lookups.Bank> banks() {
        return lookups.banks();
    }
}
