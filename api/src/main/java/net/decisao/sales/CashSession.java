package net.decisao.sales;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.envers.Audited;
import org.hibernate.type.SqlTypes;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.persistence.*;
import net.decisao.custom.CustomBaseModel;

/**
 * A cash session of an operator in a store (03 §8): opened, moved by the cash sales,
 * withdrawals and supplies, and closed with the amount counted (04 §11.6).
 */
@Entity
@Audited
@Table(indexes = @Index(name = "idx_cash_session_operator", columnList = "operatorId,status"))
public class CashSession extends CustomBaseModel {

    @RegisterForReflection
    public static class MethodTotal {

        public UUID paymentMethodId;

        public String name;

        public String kind;

        public BigDecimal amount;

        public MethodTotal() {
        }

        public MethodTotal(UUID paymentMethodId, String name, String kind, BigDecimal amount) {
            this.paymentMethodId = paymentMethodId;
            this.name = name;
            this.kind = kind;
            this.amount = amount;
        }
    }

    public UUID storeId;

    // The cash account the money is in
    public UUID financialAccountId;

    public UUID operatorId;

    // open or closed
    public String status = "open";

    public Instant openedAt;

    public BigDecimal openingAmount = BigDecimal.ZERO;

    public Instant closedAt;

    public BigDecimal closingAmountDeclared;

    public BigDecimal closingAmountExpected;

    // declared - expected
    public BigDecimal difference;

    // Totals of the sales by payment method
    @JdbcTypeCode(SqlTypes.JSON)
    public List<MethodTotal> closingSummary;

    public String notes;
}
