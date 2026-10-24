package net.decisao.storage;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.file.Files;
import java.time.Duration;
import java.util.function.UnaryOperator;

import org.eclipse.microprofile.config.inject.ConfigProperty;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.arc.Arc;
import io.quarkus.logging.Log;
import io.quarkus.narayana.jta.QuarkusTransaction;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import net.decisao.custom.CustomProblem;

/**
 * Images kept in Storage (02 §9.2, §9.3): {prefix}/{uuid v7}.{ext} and its
 * {uuid v7}_thumb.{ext}. Keys are never reused, so objects are cached forever.
 */
@ApplicationScoped
public class Images {

    private static final String CACHE_CONTROL = "public, max-age=31536000, immutable";

    @ConfigProperty(name = "storage.max-upload-bytes")
    long maxUploadBytes;

    @ConfigProperty(name = "storage.presign-ttl-seconds")
    long presignTtlSeconds;

    @Inject
    Storage storage;

    @Inject
    ImageProcessor processor;

    /**
     * Uploads the file (null removes the image), then runs swap in a new transaction with
     * the new key, which stores it and returns the key it replaces. The old objects are
     * deleted only after the commit; if the transaction fails, the new ones are deleted.
     */
    public void replace(String prefix, FileUpload file, UnaryOperator<String> swap) {
        replaceBytes(prefix, file == null ? null : read(file), swap);
    }

    // The same with the bytes of the image (e.g. a signature sent in base64)
    public void replaceBytes(String prefix, byte[] bytes, UnaryOperator<String> swap) {
        String key = bytes == null ? null : upload(prefix, bytes);
        String previous;
        try {
            previous = QuarkusTransaction.requiringNew().call(() -> swap.apply(key));
        } catch (RuntimeException e) {
            if (key != null) {
                delete(key);
            }
            throw e;
        }
        if (previous != null && !previous.equals(key)) {
            delete(previous);
        }
    }

    public String url(String key) {
        return key == null ? null
                : storage.publicUrl(key).orElseGet(
                        () -> storage.presignedGet(key, Duration.ofSeconds(presignTtlSeconds), null));
    }

    public java.util.Optional<byte[]> read(String key) {
        return key == null ? java.util.Optional.empty() : storage.read(key);
    }

    public String thumbnailUrl(String key) {
        return key == null ? null : url(thumbnailKey(key));
    }

    // For entities answered as JSON, which cannot inject the bean
    public static String urlOf(String key) {
        return key == null ? null : Arc.container().instance(Images.class).get().url(key);
    }

    public static String thumbnailUrlOf(String key) {
        return key == null ? null : Arc.container().instance(Images.class).get().thumbnailUrl(key);
    }

    // a/b/0192f7cc.png -> a/b/0192f7cc_thumb.png
    public static String thumbnailKey(String key) {
        int dot = key.lastIndexOf('.');
        return key.substring(0, dot) + "_thumb" + key.substring(dot);
    }

    // A failure leaves an orphan for the cleanup job (02 §9.5), never a failed request
    public void delete(String key) {
        for (String each : new String[] { key, thumbnailKey(key) }) {
            try {
                storage.delete(each);
            } catch (RuntimeException e) {
                Log.warnf(e, "Could not delete %s from the storage", each);
            }
        }
    }

    private byte[] read(FileUpload file) {
        tooLarge(file.size());
        try {
            return Files.readAllBytes(file.uploadedFile());
        } catch (IOException e) {
            throw new UncheckedIOException(e);
        }
    }

    private void tooLarge(long size) {
        if (size > maxUploadBytes) {
            throw new CustomProblem(413, "payload_too_large", "Arquivo muito grande",
                    "O arquivo pode ter no máximo " + maxUploadBytes / (1024 * 1024) + " MB.");
        }
    }

    private String upload(String prefix, byte[] bytes) {
        tooLarge(bytes.length);
        ImageProcessor.ProcessedImage image = processor.process(bytes);
        String key = prefix + "/" + UuidCreator.getTimeOrderedEpoch() + "." + image.extension();
        storage.put(key, image.image(), image.contentType(), CACHE_CONTROL);
        try {
            storage.put(thumbnailKey(key), image.thumbnail(), image.contentType(), CACHE_CONTROL);
        } catch (RuntimeException e) {
            delete(key);
            throw e;
        }
        return key;
    }
}
