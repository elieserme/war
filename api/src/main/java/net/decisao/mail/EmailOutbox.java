package net.decisao.mail;

import java.time.Instant;
import java.util.Map;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.type.SqlTypes;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.Table;
import net.decisao.custom.CustomTenantSchemas;

/**
 * An e-mail to send (03 §11). It is written in the business transaction, so it is sent
 * only if that commits, and MailWorker sends it with retries even if SMTP is down.
 */
@Entity
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "email_outbox")
public class EmailOutbox extends PanacheEntityBase {

    @Id
    public UUID id;

    public String companyId;

    public String toEmail;

    // welcome, invite or reset_password (MailTemplates)
    public String template;

    @JdbcTypeCode(SqlTypes.JSON)
    public Map<String, String> payload;

    public String status;

    public short attempts;

    public String lastError;

    public Instant sendAfter;

    public Instant sentAt;

    public Instant createdAt;

    public static void enqueue(String companyId, String toEmail, String template, Map<String, String> payload) {
        EmailOutbox email = new EmailOutbox();
        email.id = UuidCreator.getTimeOrderedEpoch();
        email.companyId = companyId;
        email.toEmail = toEmail;
        email.template = template;
        email.payload = payload;
        email.status = "pending";
        email.createdAt = Instant.now();
        email.sendAfter = email.createdAt;
        email.persist();
    }
}
