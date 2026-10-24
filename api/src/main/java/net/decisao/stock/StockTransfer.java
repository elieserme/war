package net.decisao.stock;

import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;

// Transfer between two warehouses: draft, then completed (moves the stock) or cancelled (03 §6)
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "stock_transfer_uni_number"))
public class StockTransfer extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // TRF-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    @NotNull
    public UUID fromWarehouseId;

    @NotNull
    public UUID toWarehouseId;

    // draft, completed or cancelled
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "draft";

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant completedAt;

    @Size(max = 5000)
    public String notes;

    @JoinColumn(name = "transferId", foreignKey = @ForeignKey(name = "stock_transfer_fk_item"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("id")
    @AuditJoinTable(name = "stock_transfer_item_link_rev")
    @Valid
    @NotEmpty
    @Size(max = 500)
    public List<StockTransferItem> items = new ArrayList<>();
}
