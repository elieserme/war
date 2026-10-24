package net.decisao.storage;

import java.time.Duration;
import java.util.Optional;

import software.amazon.awssdk.core.sync.RequestBody;
import software.amazon.awssdk.services.s3.S3Client;
import software.amazon.awssdk.services.s3.model.NoSuchKeyException;
import software.amazon.awssdk.services.s3.presigner.S3Presigner;

/**
 * Storage on any S3 compatible service (RustFS, MinIO, Cloudflare R2, AWS S3). In dev
 * mode the S3 Dev Service starts an emulator and creates the bucket; elsewhere the
 * client is configured by the S3_* variables.
 */
public class S3Storage implements Storage {

    private final S3Client s3;
    private final S3Presigner presigner;
    private final String bucket;
    private final Optional<String> publicBaseUrl;

    public S3Storage(S3Client s3, S3Presigner presigner, String bucket, Optional<String> publicBaseUrl) {
        this.s3 = s3;
        this.presigner = presigner;
        this.bucket = bucket;
        this.publicBaseUrl = publicBaseUrl.map(url -> url.endsWith("/") ? url.substring(0, url.length() - 1) : url);
    }

    @Override
    public void put(String key, byte[] bytes, String contentType, String cacheControl) {
        s3.putObject(request -> request.bucket(bucket).key(key).contentType(contentType).cacheControl(cacheControl),
                RequestBody.fromBytes(bytes));
    }

    @Override
    public void delete(String key) {
        s3.deleteObject(request -> request.bucket(bucket).key(key));
    }

    @Override
    public String presignedGet(String key, Duration ttl, String downloadName) {
        return presigner.presignGetObject(presign -> presign
                .signatureDuration(ttl)
                .getObjectRequest(get -> {
                    get.bucket(bucket).key(key);
                    if (downloadName != null) {
                        get.responseContentDisposition("attachment; filename=\"" + downloadName + "\"");
                    }
                }))
                .url().toString();
    }

    @Override
    public Optional<String> publicUrl(String key) {
        return publicBaseUrl.map(base -> base + "/" + key);
    }

    @Override
    public Optional<byte[]> read(String key) {
        try {
            return Optional.of(s3.getObjectAsBytes(request -> request.bucket(bucket).key(key)).asByteArray());
        } catch (NoSuchKeyException e) {
            return Optional.empty();
        }
    }
}
