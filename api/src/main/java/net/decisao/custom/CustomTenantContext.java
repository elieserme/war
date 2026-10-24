package net.decisao.custom;

import java.util.function.Supplier;

import io.quarkus.narayana.jta.QuarkusTransaction;
import jakarta.enterprise.context.RequestScoped;

/**
 * Runs a transaction in a given company schema, for flows whose request resolves to
 * public: signup creates the owner membership and accepting an invitation creates the
 * new member, both before the token of that company exists.
 *
 * CustomTenantResolver is asked again for every new transaction, so the work runs in a
 * new one (requiringNew) while the override is set.
 */
@RequestScoped
public class CustomTenantContext {

    private String schema;

    public String schema() {
        return schema;
    }

    public <T> T inCompany(String companyId, Supplier<T> work) {
        String previous = schema;
        schema = CustomTenantSchemas.schemaOf(companyId);
        try {
            return QuarkusTransaction.requiringNew().call(work::get);
        } finally {
            schema = previous;
        }
    }

    public void inCompany(String companyId, Runnable work) {
        inCompany(companyId, () -> {
            work.run();
            return null;
        });
    }
}
