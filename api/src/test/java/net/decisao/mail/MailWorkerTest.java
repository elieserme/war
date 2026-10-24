package net.decisao.mail;

import static org.junit.jupiter.api.Assertions.assertEquals;

import java.sql.Connection;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.util.List;

import javax.sql.DataSource;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import jakarta.inject.Inject;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// The hourly cleanup of expired tokens and invitations (02 §12)
@QuarkusTest
class MailWorkerTest {

    @Inject
    DataSource dataSource;

    @Inject
    MailWorker worker;

    @Test
    void cleanupExpiresAndThenDeletesInvitations() throws SQLException {
        Session owner = Api.signup("Loja A");
        String fresh = Api.email("recente");
        String expiring = Api.email("vencendo");
        String old = Api.email("antigo");
        String accepted = Api.email("aceito");
        for (String email : List.of(fresh, expiring, old, accepted)) {
            Api.invite(owner, email, "seller");
        }
        execute("update public.invitation set expires_at = now() - interval '1 hour' where email = ?", expiring);
        execute("update public.invitation set expires_at = now() - interval '8 days' where email = ?", old);
        execute("update public.invitation set status = 'accepted', expires_at = now() - interval '30 days'"
                + " where email = ?", accepted);

        worker.cleanup();
        assertEquals("pending", status(fresh));
        assertEquals("expired", status(expiring));
        // Expired more than 7 days ago: the first run marks it, so it is deleted too
        assertEquals(null, status(old));
        assertEquals("accepted", status(accepted));

        worker.cleanup();
        assertEquals("expired", status(expiring));
    }

    @Test
    void cleanupDeletesTokensExpiredForAWeek() throws SQLException {
        Session owner = Api.signup("Loja A");
        Api.signin(owner.email(), Api.PASSWORD);
        // The signup session expired 8 days ago, the signin session is current
        execute("update public.refresh_token set expires_at = now() - interval '8 days' where user_id = ?::uuid"
                + " and created_at < (select max(created_at) from public.refresh_token where user_id = ?::uuid)",
                owner.userId(), owner.userId());

        worker.cleanup();
        try (Connection connection = dataSource.getConnection();
                PreparedStatement query = connection.prepareStatement(
                        "select count(*) from public.refresh_token where user_id = ?::uuid")) {
            query.setString(1, owner.userId());
            try (ResultSet rows = query.executeQuery()) {
                rows.next();
                assertEquals(1, rows.getInt(1));
            }
        }
    }

    // With several replicas, a run is skipped while another one holds the job's lock
    @Test
    void cleanupSkipsWhileAnotherReplicaRunsIt() throws SQLException {
        Session owner = Api.signup("Loja A");
        String expiring = Api.email("vencendo");
        Api.invite(owner, expiring, "seller");
        execute("update public.invitation set expires_at = now() - interval '1 hour' where email = ?", expiring);

        try (Connection other = dataSource.getConnection()) {
            other.setAutoCommit(false);
            try (PreparedStatement lock = other.prepareStatement("select pg_advisory_xact_lock(?)")) {
                lock.setLong(1, MailWorker.CLEANUP_LOCK);
                lock.execute();
            }
            worker.cleanup();
            assertEquals("pending", status(expiring));
            other.rollback();
        }
        worker.cleanup();
        assertEquals("expired", status(expiring));
    }

    private void execute(String sql, String... values) throws SQLException {
        try (Connection connection = dataSource.getConnection();
                PreparedStatement statement = connection.prepareStatement(sql)) {
            for (int i = 0; i < values.length; i++) {
                statement.setString(i + 1, values[i]);
            }
            statement.executeUpdate();
        }
    }

    private String status(String email) throws SQLException {
        try (Connection connection = dataSource.getConnection();
                PreparedStatement query = connection.prepareStatement(
                        "select status from public.invitation where email = ?")) {
            query.setString(1, email.toLowerCase());
            try (ResultSet rows = query.executeQuery()) {
                return rows.next() ? rows.getString(1) : null;
            }
        }
    }
}
