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
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import net.decisao.custom.CustomMigrationPending;

/**
 * Sends email_outbox (02 §12) and cleans the expired tokens. Plain JDBC: jobs have no
 * request, so no tenant for Hibernate, and everything here is in public.
 *
 * Rows are claimed with FOR UPDATE SKIP LOCKED, so replicas never send the same e-mail. A
 * failure is retried with a growing delay, up to MAX_ATTEMPTS.
 */
@ApplicationScoped
public class MailWorker {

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
    void send() throws SQLException {
        try (Connection connection = dataSource.getConnection()) {
            connection.setAutoCommit(false);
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
    void cleanup() throws SQLException {
        try (Connection connection = dataSource.getConnection();
                PreparedStatement refresh = connection.prepareStatement(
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
