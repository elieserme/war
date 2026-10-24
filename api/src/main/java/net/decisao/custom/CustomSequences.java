package net.decisao.custom;

import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.LockModeType;

/**
 * The next number of a document (02 §10), in the caller's transaction: the row of the
 * sequence is locked until the commit, so two documents never get the same number.
 */
@ApplicationScoped
public class CustomSequences {

    public record Number(long number, String code) {
    }

    @Inject
    EntityManager em;

    public Number next(String key) {
        DocumentSequence sequence = em.find(DocumentSequence.class, key, LockModeType.PESSIMISTIC_WRITE);
        if (sequence == null) {
            throw new IllegalStateException("No document sequence " + key);
        }
        long number = sequence.nextValue++;
        String digits = String.valueOf(number);
        String code = sequence.prefix + "0".repeat(Math.max(0, sequence.padding - digits.length())) + digits;
        return new Number(number, code);
    }
}
