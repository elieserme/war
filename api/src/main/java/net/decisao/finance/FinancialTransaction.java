package net.decisao.finance;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.util.UUID;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;

/**
 * An entry in the statement of an account (03 §10), immutable: a correction is a reversal.
 * Not audited, as it is the history itself.
 */
@Entity
@Table(indexes = {
        @Index(name = "idx_financial_transaction_account", columnList = "accountId,transactionDate"),
        @Index(name = "idx_financial_transaction_installment", columnList = "installmentId") })
public class FinancialTransaction extends PanacheEntityBase {

    public static final String CREDIT = "credit";
    public static final String DEBIT = "debit";

    @Id
    public UUID id = UuidCreator.getTimeOrderedEpoch();

    public Instant createdAt = Instant.now();

    public UUID createdBy;

    public UUID accountId;

    public String direction;

    public BigDecimal amount;

    // The cash date
    public LocalDate transactionDate;

    public String description;

    public UUID categoryId;

    public UUID costCenterId;

    public UUID partnerId;

    // Settlement of an installment: the principal, interest, fine and discount in amount
    public UUID installmentId;

    public BigDecimal principalAmount;

    public BigDecimal interestAmount;

    public BigDecimal fineAmount;

    public BigDecimal discountAmount;

    public UUID transferId;

    public UUID cashSessionId;

    // settlement, manual, transfer, cash_opening, cash_withdrawal, cash_supply, cash_closing_adjustment, fee or reversal
    public String kind;

    public UUID reversalOf;

    public Instant reversedAt;

    public Boolean reconciled = false;

    public BigDecimal balanceAfter;

    // credit adds, debit takes
    public BigDecimal signed() {
        return CREDIT.equals(direction) ? amount : amount.negate();
    }
}
