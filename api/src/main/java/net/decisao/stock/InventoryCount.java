package net.decisao.stock;

import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;

/**
 * Inventory count of a warehouse (03 §6): open, counting (after the snapshot of the
 * balances), then closed (adjusts the differences) or cancelled.
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "inventory_count_uni_number"))
public class InventoryCount extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // INV-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    @NotNull
    public UUID warehouseId;

    // full: every product with stock control; category: those of categoryId and below; selected: the items given
    @NotNull
    @Pattern(regexp = "full|category|selected")
    public String scope = "full";

    public UUID categoryId;

    // open, counting, closed or cancelled
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "open";

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant startedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant closedAt;

    @Size(max = 5000)
    public String notes;

    @JoinColumn(name = "inventoryCountId", foreignKey = @ForeignKey(name = "inventory_count_fk_item"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("id")
    @AuditJoinTable(name = "inventory_count_item_link_rev")
    @Valid
    @Size(max = 20000)
    public List<InventoryCountItem> items = new ArrayList<>();
}
