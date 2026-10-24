package net.decisao.storage;

import java.util.Optional;

import org.eclipse.microprofile.config.inject.ConfigProperty;

import jakarta.enterprise.context.ApplicationScoped;
import jakarta.enterprise.inject.Produces;
import software.amazon.awssdk.services.s3.S3Client;
import software.amazon.awssdk.services.s3.presigner.S3Presigner;

/**
 * The Storage of STORAGE_BACKEND. The S3 beans are injected directly, since the extension
 * builds only the clients it finds injection points for; they are lazy proxies, so the
 * memory backend never connects.
 */
public class StorageProducer {

    @Produces
    @ApplicationScoped
    Storage storage(@ConfigProperty(name = "storage.backend") String backend,
            @ConfigProperty(name = "storage.bucket") String bucket,
            @ConfigProperty(name = "storage.public-base-url") Optional<String> publicBaseUrl,
            S3Client s3, S3Presigner presigner) {
        return switch (backend) {
            case "s3" -> new S3Storage(s3, presigner, bucket, publicBaseUrl);
            case "memory" -> new MemoryStorage();
            default -> throw new IllegalStateException("Unknown STORAGE_BACKEND " + backend + ", use s3 or memory");
        };
    }
}
