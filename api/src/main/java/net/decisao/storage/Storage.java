package net.decisao.storage;

import java.time.Duration;
import java.util.Optional;

/**
 * Object storage (02 §9.1). The database keeps only the key, never a URL: URLs are made
 * per response, public when S3_PUBLIC_BASE_URL is set, presigned otherwise.
 */
public interface Storage {

    void put(String key, byte[] bytes, String contentType, String cacheControl);

    void delete(String key);

    String presignedGet(String key, Duration ttl, String downloadName);

    // Present when S3_PUBLIC_BASE_URL is set
    Optional<String> publicUrl(String key);

    // The object's bytes, empty when it does not exist (the logo of the reports, 02 §17.2)
    Optional<byte[]> read(String key);
}
