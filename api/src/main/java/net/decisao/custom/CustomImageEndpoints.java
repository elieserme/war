package net.decisao.custom;

import java.util.UUID;
import java.util.function.BiConsumer;
import java.util.function.Function;

import org.jboss.resteasy.reactive.multipart.FileUpload;

import jakarta.persistence.EntityManager;
import jakarta.ws.rs.NotFoundException;
import net.decisao.auth.AuthResourceV1;
import net.decisao.storage.Images;

/**
 * The image of a record (PUT/DELETE /{r}/{id}/image, 02 §9): kept at
 * {companyId}/{folder}/{id}/{uuid}.{ext}, the old one deleted after the commit.
 */
public final class CustomImageEndpoints {

    private CustomImageEndpoints() {
    }

    // A PUT without the file field is a 422
    public static FileUpload required(FileUpload file) {
        return AuthResourceV1.requireFile(file);
    }

    // file null removes the image
    public static <E> void replace(EntityManager em, Images images, String companyId, String folder,
            Class<E> type, UUID id, FileUpload file, Function<E, String> get, BiConsumer<E, String> set) {
        E found = em.find(type, id);
        if (found == null) {
            throw new NotFoundException();
        }
        // The change is made in another transaction; the record is read again after it
        em.detach(found);
        images.replace(companyId + "/" + folder + "/" + id, file,
                key -> {
                    E entity = em.find(type, id);
                    if (entity == null) {
                        throw new NotFoundException();
                    }
                    String previous = get.apply(entity);
                    set.accept(entity, key);
                    return previous;
                });
    }
}
