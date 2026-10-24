package net.decisao.finance;

import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// Chart of accounts: income and expense categories in a tree (03 §10)
@Entity
@Audited
@Table(indexes = @Index(name = "idx_financial_category_parent", columnList = "parentId"))
public class FinancialCategory extends CustomBaseModel {

    // FK in the migration; the API checks it exists and has the same kind
    public UUID parentId;

    // '1.01'
    @Size(max = 50)
    public String code;

    @NotBlank
    @Size(max = 255)
    public String name;

    @NotNull
    @Pattern(regexp = "income|expense")
    public String kind;

    @Pattern(regexp = "gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other")
    public String dreGroup;

    // The categories of the tenant seed (02 §11): they cannot be deleted
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Boolean isSystem = false;

    @NotNull
    public Boolean active = true;
}
