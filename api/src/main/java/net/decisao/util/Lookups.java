package net.decisao.util;

import java.time.LocalDate;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.Objects;

import org.eclipse.microprofile.config.inject.ConfigProperty;
import org.eclipse.microprofile.rest.client.inject.RestClient;

import io.quarkus.cache.CacheResult;
import io.quarkus.logging.Log;
import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.ws.rs.WebApplicationException;
import net.decisao.custom.CustomProblem;

/**
 * Lookups of public data in external services (04 §13), cached per instance: CEP 30 days,
 * CNPJ 7 days, cities and banks 30 days (application.properties). Failures are not cached.
 * With EXTERNAL_LOOKUPS_ENABLED=false nothing is called and every lookup answers 503.
 */
@ApplicationScoped
public class Lookups {

    @RegisterForReflection
    public record Address(String zipCode, String street, String district, String city, String cityIbgeCode,
            String state) {
    }

    @RegisterForReflection
    public record CompanyAddress(String zipCode, String street, String number, String complement, String district,
            String city, String cityIbgeCode, String state) {
    }

    @RegisterForReflection
    public record Cnae(String code, String description) {
    }

    @RegisterForReflection
    public record CompanyData(String cnpj, String legalName, String tradeName, String status, LocalDate openedAt,
            Cnae cnae, String email, String phone, CompanyAddress address) {
    }

    @RegisterForReflection
    public record City(String ibgeCode, String name) {
    }

    @RegisterForReflection
    public record Bank(String code, String name, String fullName, String ispb) {
    }

    @ConfigProperty(name = "external-lookups.enabled")
    boolean enabled;

    @Inject
    @RestClient
    BrasilApiClient brasilApi;

    @Inject
    @RestClient
    ViaCepClient viaCep;

    @Inject
    @RestClient
    IbgeClient ibge;

    // BrasilAPI first; ViaCEP when BrasilAPI fails for another reason than an unknown CEP
    @CacheResult(cacheName = "lookup-cep")
    public Address cep(String cep) {
        requireEnabled();
        try {
            BrasilApiClient.Cep found = brasilApi.cep(cep);
            return new Address(digits(found.cep()), blank(found.street()), blank(found.neighborhood()),
                    blank(found.city()), found.ibge() == null ? null : blank(found.ibge().city()), found.state());
        } catch (WebApplicationException e) {
            if (e.getResponse().getStatus() == 404) {
                throw notFound("CEP não encontrado.");
            }
            Log.warnf("BrasilAPI failed for CEP %s with %d, trying ViaCEP", cep, e.getResponse().getStatus());
        } catch (RuntimeException e) {
            Log.warnf("BrasilAPI failed for CEP %s (%s), trying ViaCEP", cep, e.getMessage());
        }
        ViaCepClient.Cep found = call(() -> viaCep.cep(cep), "CEP não encontrado.");
        if (found.erro() != null) {
            throw notFound("CEP não encontrado.");
        }
        return new Address(digits(found.cep()), blank(found.logradouro()), blank(found.bairro()),
                blank(found.localidade()), blank(found.ibge()), found.uf());
    }

    @CacheResult(cacheName = "lookup-cnpj")
    public CompanyData cnpj(String cnpj) {
        requireEnabled();
        BrasilApiClient.Cnpj found = call(() -> brasilApi.cnpj(cnpj), "CNPJ não encontrado.");
        String street = found.streetType() == null || found.logradouro() == null
                || found.logradouro().toUpperCase(Locale.ROOT).startsWith(found.streetType().toUpperCase(Locale.ROOT))
                        ? found.logradouro()
                        : found.streetType() + " " + found.logradouro();
        return new CompanyData(found.cnpj(), blank(found.legalName()), blank(found.tradeName()),
                blank(found.status()), found.openedAt() == null ? null : LocalDate.parse(found.openedAt()),
                found.cnaeCode() == null ? null
                        : new Cnae(String.format("%07d", found.cnaeCode()), blank(found.cnaeDescription())),
                blank(found.email()), digits(found.phone()),
                new CompanyAddress(digits(found.cep()), blank(street), blank(found.numero()),
                        blank(found.complemento()), blank(found.bairro()), blank(found.municipio()),
                        found.cityIbgeCode() == null ? null : String.valueOf(found.cityIbgeCode()), found.uf()));
    }

    @CacheResult(cacheName = "lookup-cities")
    public List<City> cities(String state) {
        requireEnabled();
        return call(() -> ibge.cities(state), "UF não encontrada.").stream()
                .map(city -> new City(String.valueOf(city.id()), city.nome()))
                .sorted(Comparator.comparing(City::name))
                .toList();
    }

    // Only banks with a COMPE code, by code
    @CacheResult(cacheName = "lookup-banks")
    public List<Bank> banks() {
        requireEnabled();
        return call(brasilApi::banks, "Lista de bancos indisponível.").stream()
                .filter(bank -> bank.code() != null)
                .map(bank -> new Bank(String.format("%03d", bank.code()), bank.name(), bank.fullName(), bank.ispb()))
                .sorted(Comparator.comparing(Bank::code))
                .toList();
    }

    private void requireEnabled() {
        if (!enabled) {
            throw new CustomProblem(503, "lookups_disabled", "Consulta indisponível",
                    "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).");
        }
    }

    private static <T> T call(java.util.function.Supplier<T> request, String notFound) {
        try {
            return Objects.requireNonNull(request.get());
        } catch (WebApplicationException e) {
            if (e.getResponse().getStatus() == 404) {
                throw notFound(notFound);
            }
            throw unavailable(e);
        } catch (RuntimeException e) {
            throw unavailable(e);
        }
    }

    private static CustomProblem notFound(String detail) {
        return new CustomProblem(404, "not_found", "Não encontrado", detail);
    }

    private static CustomProblem unavailable(RuntimeException e) {
        Log.warnf("External lookup failed: %s", e.getMessage());
        return new CustomProblem(503, "lookup_unavailable", "Consulta indisponível",
                "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.");
    }

    private static String blank(String value) {
        return value == null || value.isBlank() ? null : value.trim();
    }

    private static String digits(String value) {
        String digits = value == null ? null : value.replaceAll("[^0-9]", "");
        return digits == null || digits.isEmpty() ? null : digits;
    }
}
