package net.decisao.mail;

import java.sql.Connection;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.sql.Timestamp;
import java.time.Duration;
import java.time.Instant;
import java.util.Map;
import java.util.UUID;

import javax.sql.DataSource;

import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.ObjectMapper;

import io.quarkus.logging.Log;
import io.quarkus.mailer.Mailer;
import io.quarkus.scheduler.Scheduled;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import net.decisao.custom.CustomMigrationPending;

/**
 * Sends email_outbox (02 §12) and cleans the expired tokens. Plain JDBC: jobs have no
 * request, so no tenant for Hibernate, and everything here is in public.
 *
 * Each run takes a transaction-scoped advisory lock of its job and skips the run when
 * another replica holds it, so with several replicas a job runs on one at a time. Rows
 * are also claimed with FOR UPDATE SKIP LOCKED. A failure is retried with a growing
 * delay (1 min, 2 min, ...), up to MAX_ATTEMPTS.
 *
 * The jobs run on virtual threads (02 §3.2): JDBC and SMTP block them, not a worker thread.
 */
@ApplicationScoped
public class MailWorker {

    // Advisory lock keys of the jobs (pg_try_advisory_xact_lock)
    static final long SEND_LOCK = 1_001;
    static final long CLEANUP_LOCK = 1_002;

    private static final int MAX_ATTEMPTS = 5;
    private static final int BATCH = 20;
    private static final TypeReference<Map<String, String>> PAYLOAD = new TypeReference<>() {
    };

    @Inject
    DataSource dataSource;

    @Inject
    Mailer mailer;

    @Inject
    ObjectMapper objectMapper;

    @Scheduled(every = "10s", concurrentExecution = Scheduled.ConcurrentExecution.SKIP,
            skipExecutionIf = CustomMigrationPending.class)
    @RunOnVirtualThread
    void send() throws SQLException {
        try (Connection connection = dataSource.getConnection()) {
            connection.setAutoCommit(false);
            if (!lock(connection, SEND_LOCK)) {
                connection.rollback();
                return;
            }
            try (PreparedStatement select = connection.prepareStatement("""
                    select id, to_email, template, payload::text, attempts from public.email_outbox
                    where status = 'pending' and send_after <= now()
                    order by send_after limit ? for update skip locked""")) {
                select.setInt(1, BATCH);
                try (ResultSet rows = select.executeQuery()) {
                    while (rows.next()) {
                        deliver(connection, rows.getObject(1, UUID.class), rows.getString(2), rows.getString(3),
                                rows.getString(4), rows.getShort(5));
                    }
                }
            }
            connection.commit();
        }
    }

    // Tokens and invitations expired for more than 7 days
    @Scheduled(every = "1h", concurrentExecution = Scheduled.ConcurrentExecution.SKIP,
            skipExecutionIf = CustomMigrationPending.class)
    @RunOnVirtualThread
    void cleanup() throws SQLException {
        try (Connection connection = dataSource.getConnection()) {
            connection.setAutoCommit(false);
            if (lock(connection, CLEANUP_LOCK)) {
                clean(connection);
            }
            connection.commit();
        }
    }

    private static void clean(Connection connection) throws SQLException {
        try (PreparedStatement refresh = connection.prepareStatement(
                        "delete from public.refresh_token where expires_at < now() - interval '7 days'");
                PreparedStatement reset = connection.prepareStatement(
                        "delete from public.password_reset_token where expires_at < now() - interval '7 days'");
                PreparedStatement expire = connection.prepareStatement(
                        "update public.invitation set status = 'expired' where status = 'pending' and expires_at < now()");
                // Accepted and revoked invitations stay, as the record of who joined or was turned away
                PreparedStatement invitations = connection.prepareStatement(
                        "delete from public.invitation where status = 'expired' and expires_at < now() - interval '7 days'")) {
            refresh.executeUpdate();
            reset.executeUpdate();
            expire.executeUpdate();
            invitations.executeUpdate();
        }
    }

    // False when another replica runs the job; released at the end of the transaction
    private static boolean lock(Connection connection, long key) throws SQLException {
        try (PreparedStatement lock = connection.prepareStatement("select pg_try_advisory_xact_lock(?)")) {
            lock.setLong(1, key);
            try (ResultSet row = lock.executeQuery()) {
                return row.next() && row.getBoolean(1);
            }
        }
    }

    private void deliver(Connection connection, UUID id, String to, String template, String payload, short attempts)
            throws SQLException {
        try {
            mailer.send(MailTemplates.render(template, to, objectMapper.readValue(payload, PAYLOAD)));
            try (PreparedStatement sent = connection.prepareStatement(
                    "update public.email_outbox set status = 'sent', sent_at = now(), attempts = ? where id = ?")) {
                sent.setShort(1, (short) (attempts + 1));
                sent.setObject(2, id);
                sent.executeUpdate();
            }
        } catch (Exception e) {
            int attempt = attempts + 1;
            Log.warnf(e, "E-mail %s (%s) failed, attempt %d", id, template, attempt);
            try (PreparedStatement failed = connection.prepareStatement("""
                    update public.email_outbox set status = ?, attempts = ?, last_error = ?, send_after = ?
                    where id = ?""")) {
                failed.setString(1, attempt >= MAX_ATTEMPTS ? "failed" : "pending");
                failed.setShort(2, (short) attempt);
                failed.setString(3, String.valueOf(e.getMessage()));
                failed.setTimestamp(4, Timestamp.from(Instant.now().plus(Duration.ofMinutes(attempt))));
                failed.setObject(5, id);
                failed.executeUpdate();
            }
        }
    }
}
