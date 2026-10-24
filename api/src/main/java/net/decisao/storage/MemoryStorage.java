package net.decisao.storage;

import java.time.Duration;
import java.util.Map;
import java.util.Optional;
import java.util.concurrent.ConcurrentHashMap;

// Storage in memory, for tests (STORAGE_BACKEND=memory); URLs point nowhere
public class MemoryStorage implements Storage {

    public record StoredObject(byte[] bytes, String contentType, String cacheControl) {
    }

    private final Map<String, StoredObject> objects = new ConcurrentHashMap<>();

    @Override
    public void put(String key, byte[] bytes, String contentType, String cacheControl) {
        objects.put(key, new StoredObject(bytes.clone(), contentType, cacheControl));
    }

    @Override
    public void delete(String key) {
        objects.remove(key);
    }

    @Override
    public String presignedGet(String key, Duration ttl, String downloadName) {
        return "memory://" + key + "?ttl=" + ttl.toSeconds();
    }

    @Override
    public Optional<String> publicUrl(String key) {
        return Optional.empty();
    }

    @Override
    public Optional<byte[]> read(String key) {
        return get(key).map(StoredObject::bytes);
    }

    public Optional<StoredObject> get(String key) {
        return Optional.ofNullable(objects.get(key));
    }
}
