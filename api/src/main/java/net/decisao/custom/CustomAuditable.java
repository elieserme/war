package net.decisao.custom;

import java.util.UUID;

/**
 * Contract for entities audited by {@link CustomAuditListener}.
 *
 * The listener callbacks receive this type so entities that do not extend
 * {@link CustomBaseModel} (e.g. net.decisao.auth.User and net.decisao.auth.Company)
 * can register the same listener. Passing a parameter type the entity does not
 * extend makes JPA fail with IllegalArgumentException: argument type mismatch.
 */
public interface CustomAuditable {

    void setCreatedBy(UUID createdBy);

    void setUpdatedBy(UUID updatedBy);

    void setDeletedBy(UUID deletedBy);

}
