package net.decisao.auth;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Locale;

import org.bouncycastle.crypto.generators.Argon2BytesGenerator;
import org.bouncycastle.crypto.generators.OpenBSDBCrypt;
import org.bouncycastle.crypto.params.Argon2Parameters;

import jakarta.enterprise.context.ApplicationScoped;

/**
 * Argon2id password hashes (02 §5.2) as PHC strings, with the OWASP parameters:
 * $argon2id$v=19$m=19456,t=2,p=1$salt$hash.
 *
 * Bcrypt hashes of the first model are still accepted, and needsRehash() tells signin to
 * replace them. A bean and not static, so the SecureRandom is created at runtime and not
 * in the native image heap.
 */
@ApplicationScoped
public class PasswordHasher {

    private static final int MEMORY_KIB = 19456;
    private static final int ITERATIONS = 2;
    private static final int PARALLELISM = 1;
    private static final int SALT_BYTES = 16;
    private static final int HASH_BYTES = 32;
    private static final String PREFIX = "$argon2id$v=19$m=" + MEMORY_KIB + ",t=" + ITERATIONS + ",p=" + PARALLELISM
            + "$";
    private static final Base64.Encoder ENCODER = Base64.getEncoder().withoutPadding();
    private static final Base64.Decoder DECODER = Base64.getDecoder();

    private final SecureRandom random = new SecureRandom();

    // Compared against when the e-mail does not exist, so both cases take the same time
    private volatile String dummy;

    public String hash(String password) {
        byte[] salt = new byte[SALT_BYTES];
        random.nextBytes(salt);
        return PREFIX + ENCODER.encodeToString(salt) + "$"
                + ENCODER.encodeToString(argon2(password, salt, MEMORY_KIB, ITERATIONS, PARALLELISM));
    }

    public boolean matches(String password, String hash) {
        if (password == null || hash == null) {
            return false;
        }
        if (hash.startsWith("$2")) {
            return OpenBSDBCrypt.checkPassword(hash, password.toCharArray());
        }
        // ["", "argon2id", "v=19", "m=19456,t=2,p=1", salt, hash]
        String[] parts = hash.split("\\$");
        if (parts.length != 6 || !"argon2id".equals(parts[1])) {
            return false;
        }
        int memory = 0;
        int iterations = 0;
        int parallelism = 0;
        for (String parameter : parts[3].split(",")) {
            String[] pair = parameter.split("=", 2);
            int value = Integer.parseInt(pair[1]);
            switch (pair[0]) {
                case "m" -> memory = value;
                case "t" -> iterations = value;
                case "p" -> parallelism = value;
                default -> {
                    return false;
                }
            }
        }
        byte[] expected = DECODER.decode(parts[5]);
        byte[] actual = argon2(password, DECODER.decode(parts[4]), memory, iterations, parallelism);
        return MessageDigest.isEqual(expected, actual);
    }

    public boolean needsRehash(String hash) {
        return !hash.startsWith(PREFIX);
    }

    // Spends the same time as a real check, for unknown e-mails
    public void matchDummy(String password) {
        if (dummy == null) {
            dummy = hash("dummy-password-0");
        }
        matches(password, dummy);
    }

    // Password policy (02 §5.2); empty when the password is acceptable
    public List<String> policyErrors(String password, String email) {
        List<String> errors = new ArrayList<>();
        if (password == null || password.length() < 8) {
            errors.add("A senha deve ter ao menos 8 caracteres.");
        } else if (password.length() > 128) {
            errors.add("A senha deve ter no máximo 128 caracteres.");
        }
        if (password != null && (!password.chars().anyMatch(Character::isLetter)
                || !password.chars().anyMatch(Character::isDigit))) {
            errors.add("A senha deve ter ao menos uma letra e um número.");
        }
        if (password != null && email != null
                && password.trim().toLowerCase(Locale.ROOT).equals(email.trim().toLowerCase(Locale.ROOT))) {
            errors.add("A senha não pode ser igual ao e-mail.");
        }
        return errors;
    }

    private static byte[] argon2(String password, byte[] salt, int memory, int iterations, int parallelism) {
        Argon2BytesGenerator generator = new Argon2BytesGenerator();
        generator.init(new Argon2Parameters.Builder(Argon2Parameters.ARGON2_id)
                .withVersion(Argon2Parameters.ARGON2_VERSION_13)
                .withMemoryAsKB(memory)
                .withIterations(iterations)
                .withParallelism(parallelism)
                .withSalt(salt)
                .build());
        byte[] hash = new byte[HASH_BYTES];
        generator.generateBytes(password.getBytes(StandardCharsets.UTF_8), hash);
        return hash;
    }
}
