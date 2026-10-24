package net.decisao.user;

import java.util.HashSet;
import java.util.Set;

import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.CollectionTable;
import jakarta.persistence.Column;
import jakarta.persistence.ElementCollection;
import jakarta.persistence.Entity;
import jakarta.persistence.FetchType;
import jakarta.persistence.JoinColumn;
import jakarta.persistence.Table;
import jakarta.persistence.UniqueConstraint;
import net.decisao.custom.CustomBaseModel;

/**
 * A set of permissions of the company (04 §2). The system roles come from the tenant
 * migration; owner has no permissions of its own, it is granted the whole catalog.
 */
@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "code" }, name = "role_uni_code") })
public class Role extends CustomBaseModel {

    public static final String OWNER = "owner";

    public String code;

    public String name;

    public String description;

    // System roles cannot be deleted nor have the code changed; set only by the seed
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public boolean isSystem;

    @ElementCollection(fetch = FetchType.EAGER)
    @CollectionTable(name = "role_permission", joinColumns = @JoinColumn(name = "role_id"))
    @Column(name = "permission_code")
    public Set<String> permissionCodes = new HashSet<>();

    public static Role findByCode(String code) {
        return find("code", code).firstResult();
    }
}
