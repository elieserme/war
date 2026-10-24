package net.decisao.sales;

import java.sql.Connection;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.sql.Statement;
import java.util.ArrayList;
import java.util.List;

import javax.sql.DataSource;

import io.quarkus.scheduler.Scheduled;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import net.decisao.custom.CustomMigrationPending;
import net.decisao.custom.CustomTenantSchemas;

/**
 * Quotes past their validity become expired (04 §11.3), every hour in every company. A
 * direct update: it makes no revision, as a job of the system.
 */
@ApplicationScoped
public class QuoteExpiry {

    static final long LOCK = 1_101;

    @Inject
    DataSource dataSource;

    @Scheduled(every = "1h", delayed = "1m", concurrentExecution = Scheduled.ConcurrentExecution.SKIP,
            skipExecutionIf = CustomMigrationPending.class)
    @RunOnVirtualThread
    void expire() throws SQLException {
        try (Connection connection = dataSource.getConnection()) {
            connection.setAutoCommit(false);
            if (lock(connection)) {
                expire(connection);
            }
            connection.commit();
        }
    }

    static int expire(Connection connection) throws SQLException {
        List<String> schemas = new ArrayList<>();
        try (Statement select = connection.createStatement();
                // Only the companies whose schema was made
                ResultSet rows = select.executeQuery("select c.id from public.company c"
                        + " join information_schema.schemata s on s.schema_name = 'tenant_' || lower(c.id)")) {
            while (rows.next()) {
                schemas.add(CustomTenantSchemas.schemaOf(rows.getString(1)));
            }
        }
        int expired = 0;
        for (String schema : schemas) {
            // The schema name comes from schemaOf, which only takes valid company ids
            try (PreparedStatement update = connection.prepareStatement("update " + schema + ".sales_order"
                    + " set status = 'expired', updated_at = now() where status = 'quote'"
                    + " and valid_until < (now() at time zone 'America/Sao_Paulo')::date")) {
                expired += update.executeUpdate();
            }
        }
        return expired;
    }

    private static boolean lock(Connection connection) throws SQLException {
        try (PreparedStatement lock = connection.prepareStatement("select pg_try_advisory_xact_lock(?)")) {
            lock.setLong(1, LOCK);
            try (ResultSet row = lock.executeQuery()) {
                return row.next() && row.getBoolean(1);
            }
        }
    }
}
