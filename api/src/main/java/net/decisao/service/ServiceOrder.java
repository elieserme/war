package net.decisao.service;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;
import org.hibernate.type.SqlTypes;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.storage.Images;

/**
 * A service order (03 §9): open, diagnosed, approved by the customer, worked on, completed
 * (parts out of the stock) and delivered (money in), or cancelled (04 §11.4).
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "service_order_uni_number"),
        indexes = {
                @Index(name = "idx_service_order_status", columnList = "status"),
                @Index(name = "idx_service_order_technician", columnList = "technicianId,status") })
public class ServiceOrder extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // OS-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    // open, diagnosing, awaiting_approval, approved, in_progress, awaiting_parts, completed, delivered, cancelled
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "open";

    @NotNull
    @Pattern(regexp = "low|normal|high|urgent")
    public String priority = "normal";

    @NotNull
    public UUID customerId;

    @Size(max = 255)
    public String contactName;

    @Size(max = 20)
    public String contactPhone;

    @NotNull
    public UUID storeId;

    // The default warehouse of the store when not given
    public UUID warehouseId;

    // Assigned with POST /assign (or on create)
    public UUID technicianId;

    // Who opened it when not given
    public UUID attendantId;

    @NotNull
    @Pattern(regexp = "in_store|on_site|remote")
    public String serviceLocation = "in_store";

    @JdbcTypeCode(SqlTypes.JSON)
    public Map<String, String> serviceAddress;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant openedAt;

    public Instant promisedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant startedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant completedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant deliveredAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant cancelledAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String cancelReason;

    // What the customer reported
    @NotBlank
    @Size(max = 5000)
    public String reportedIssue;

    // Technical report
    @Size(max = 5000)
    public String diagnosis;

    // The work done
    @Size(max = 5000)
    public String solution;

    @Size(max = 5000)
    public String internalNotes;

    // Printed
    @Size(max = 5000)
    public String customerNotes;

    // pending (awaiting the customer), approved or rejected
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String approvalStatus;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant approvedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String approvedByName;

    // presencial, whatsapp, telefone, email
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String approvalChannel;

    @NotNull
    @Min(0)
    @Max(3650)
    public Integer warrantyDays = 90;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public LocalDate warrantyUntil;

    // Σ totals of the parts and of the services
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal subtotalProducts = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal subtotalServices = BigDecimal.ZERO;

    // General discount
    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal otherAmount = BigDecimal.ZERO;

    // subtotalProducts + subtotalServices − discountAmount + otherAmount
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal paidAmount = BigDecimal.ZERO;

    // The parts are reserved while the work is on (in_progress, awaiting_parts)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Boolean stockReserved = false;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String customerSignaturePath;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String technicianSignaturePath;

    // When invoiced as a sale (not made by the API yet)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public UUID salesOrderId;

    public UUID paymentTermId;

    @JoinColumn(name = "serviceOrderId", foreignKey = @ForeignKey(name = "service_order_fk_equipment"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("id")
    @AuditJoinTable(name = "service_order_equipment_link_rev")
    @Valid
    @Size(max = 50)
    public List<ServiceOrderEquipment> equipments = new ArrayList<>();

    @JoinColumn(name = "serviceOrderId", foreignKey = @ForeignKey(name = "service_order_fk_item"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("line")
    @AuditJoinTable(name = "service_order_item_link_rev")
    @Valid
    @Size(max = 500)
    public List<ServiceOrderItem> items = new ArrayList<>();

    // The status history, filled when the order is answered
    @Transient
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public List<ServiceOrderStatusHistory> history;

    public String getCustomerSignatureUrl() {
        return Images.urlOf(customerSignaturePath);
    }

    public String getTechnicianSignatureUrl() {
        return Images.urlOf(technicianSignaturePath);
    }

    // Promised for before now and not done yet
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public boolean getOverdue() {
        return promisedAt != null && promisedAt.isBefore(Instant.now())
                && !List.of("completed", "delivered", "cancelled").contains(status);
    }
}
