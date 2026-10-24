package net.decisao.custom;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;

// Numbering of a kind of document in the company (02 §10); derived, not audited
@Entity
public class DocumentSequence extends PanacheEntityBase {

    @Id
    public String key;

    public String prefix;

    public short padding;

    public long nextValue;
}
