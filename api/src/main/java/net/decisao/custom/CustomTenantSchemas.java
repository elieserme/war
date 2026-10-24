package net.decisao.custom;

import java.sql.Connection;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.sql.Statement;
import java.util.Collections;
import java.util.List;
import java.util.Locale;
import java.util.regex.Pattern;

import javax.sql.DataSource;

import org.flywaydb.core.Flyway;
import org.flywaydb.core.api.Location;
import org.flywaydb.core.api.configuration.FluentConfiguration;

import io.quarkus.flyway.runtime.QuarkusFlywayClassProvider;
import io.quarkus.flyway.runtime.QuarkusFlywayResourceProvider;
import io.quarkus.flyway.runtime.QuarkusPathLocationScanner;
import io.quarkus.logging.Log;
import io.quarkus.runtime.StartupEvent;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.enterprise.event.Observes;
import jakarta.inject.Inject;

/**
 * One PostgreSQL schema per company (Hibernate SCHEMA multitenancy).
 *
 * public keeps what is shared and needed before a token exists: company and
 * custom_user (signup and signin), migrated from db/migration. Their entities are
 * pinned to public, so they read the same from any schema. Each company schema
 * keeps the business tables and its own Envers rev table, migrated from db/tenant.
 *
 * Quarkus' migrate-at-start is off because it would run both locations on public.
 * Both are listed in quarkus.flyway.locations only so their files are collected at
 * build time, which QuarkusPathLocationScanner needs to find them in the native image.
 */
@ApplicationScoped
public class CustomTenantSchemas {

    public static final String PUBLIC_SCHEMA = "public";

    private static final String PUBLIC_LOCATION = "db/migration";
    private static final String TENANT_LOCATION = "db/tenant";
    private static final Pattern COMPANY_ID = Pattern.compile("[0-9A-Za-z]{11,14}");

    @Inject
    DataSource dataSource;

    // The company id is a CNPJ or CPF, so it is safe as part of an identifier once checked
    public static String schemaOf(String companyId) {
        if (companyId == null || !COMPANY_ID.matcher(companyId).matches()) {
            throw new IllegalArgumentException("Invalid company id");
        }
        return "tenant_" + companyId.toLowerCase(Locale.ROOT);
    }

    private volatile boolean migrated;

    void onStart(@Observes StartupEvent event) throws SQLException {
        flyway(PUBLIC_SCHEMA, PUBLIC_LOCATION).migrate();
        // One broken company schema must not keep the API down for every other company
        for (String companyId : companyIds()) {
            try {
                migrate(companyId);
            } catch (RuntimeException e) {
                Log.errorf(e, "Failed to migrate the schema of company %s", companyId);
            }
        }
        migrated = true;
    }

    // The scheduler starts before this observer, so jobs wait for it (CustomMigrationPending)
    public boolean migrated() {
        return migrated;
    }

    // Creates the company schema when missing; safe to call again
    public void migrate(String companyId) {
        String schema = schemaOf(companyId);
        Log.infof("Migrating tenant schema %s", schema);
        flyway(schema, TENANT_LOCATION).migrate();
    }

    private List<String> companyIds() throws SQLException {
        try (Connection connection = dataSource.getConnection();
                Statement statement = connection.createStatement();
                ResultSet resultSet = statement.executeQuery("select id from public.company")) {
            List<String> ids = new java.util.ArrayList<>();
            while (resultSet.next()) {
                ids.add(resultSet.getString(1));
            }
            return ids;
        }
    }

    private Flyway flyway(String schema, String location) {
        FluentConfiguration configuration = Flyway.configure()
                .dataSource(dataSource)
                .defaultSchema(schema)
                .schemas(schema)
                .locations(location);
        List<Location> locations = List.of(Location.fromPath("classpath:", location));
        return configuration
                .resourceProvider(new QuarkusFlywayResourceProvider(
                        new QuarkusPathLocationScanner(configuration, locations).scanForResources()))
                .javaMigrationClassProvider(new QuarkusFlywayClassProvider<>(Collections.emptyList()))
                .load();
    }
}
