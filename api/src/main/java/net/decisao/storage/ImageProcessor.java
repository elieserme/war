package net.decisao.storage;

import java.awt.Graphics2D;
import java.awt.RenderingHints;
import java.awt.geom.AffineTransform;
import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.util.Arrays;
import java.util.Iterator;
import java.util.concurrent.Semaphore;

import javax.imageio.IIOImage;
import javax.imageio.ImageIO;
import javax.imageio.ImageReader;
import javax.imageio.ImageWriteParam;
import javax.imageio.ImageWriter;
import javax.imageio.stream.ImageInputStream;
import javax.imageio.stream.ImageOutputStream;

import org.eclipse.microprofile.config.inject.ConfigProperty;

import com.drew.imaging.ImageMetadataReader;
import com.drew.metadata.Metadata;
import com.drew.metadata.exif.ExifIFD0Directory;

import jakarta.annotation.PostConstruct;
import jakarta.enterprise.context.ApplicationScoped;
import net.decisao.custom.CustomProblem;

/**
 * Normalizes uploaded images (02 §9.3): JPEG, PNG or WebP by content, at most 8000×8000,
 * turned by the EXIF orientation, without metadata, at most 1600 px on the longest side
 * plus a 320 px thumbnail. Written as JPEG (quality 0.82), or PNG when there is
 * transparency: ImageIO cannot write WebP without a native library.
 *
 * Decoding takes a lot of memory, so at most IMAGE_MAX_CONCURRENT run at once.
 */
@ApplicationScoped
public class ImageProcessor {

    private static final int MAX_INPUT_SIDE = 8000;
    private static final int MAX_SIDE = 1600;
    private static final int THUMB_SIDE = 320;
    private static final float JPEG_QUALITY = 0.82f;

    public record ProcessedImage(byte[] image, byte[] thumbnail, String contentType, String extension) {
    }

    @ConfigProperty(name = "storage.image-max-concurrent")
    int maxConcurrent;

    private Semaphore permits;

    @PostConstruct
    void init() {
        permits = new Semaphore(maxConcurrent, true);
        // The TwelveMonkeys readers (WebP, better JPEG) register on the application class loader
        ImageIO.scanForPlugins();
    }

    public ProcessedImage process(byte[] bytes) {
        if (!isJpeg(bytes) && !isPng(bytes) && !isWebp(bytes)) {
            throw new CustomProblem(415, "unsupported_media_type", "Tipo de arquivo não suportado",
                    "Envie uma imagem JPEG, PNG ou WebP.");
        }
        try {
            permits.acquire();
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            throw new IllegalStateException("Interrupted while waiting to process an image", e);
        }
        try {
            BufferedImage source = orient(decode(bytes), orientation(bytes));
            boolean alpha = source.getColorModel().hasAlpha();
            BufferedImage image = scale(source, MAX_SIDE, alpha);
            BufferedImage thumbnail = scale(image, THUMB_SIDE, alpha);
            return alpha
                    ? new ProcessedImage(png(image), png(thumbnail), "image/png", "png")
                    : new ProcessedImage(jpeg(image), jpeg(thumbnail), "image/jpeg", "jpg");
        } catch (IOException e) {
            throw invalid();
        } finally {
            permits.release();
        }
    }

    // The size is read from the header first, so a huge image is refused before decoding
    private static BufferedImage decode(byte[] bytes) throws IOException {
        try (ImageInputStream input = ImageIO.createImageInputStream(new ByteArrayInputStream(bytes))) {
            Iterator<ImageReader> readers = ImageIO.getImageReaders(input);
            if (!readers.hasNext()) {
                throw invalid();
            }
            ImageReader reader = readers.next();
            try {
                reader.setInput(input, true, true);
                if (reader.getWidth(0) > MAX_INPUT_SIDE || reader.getHeight(0) > MAX_INPUT_SIDE) {
                    throw CustomProblem.validation("file", "A imagem pode ter no máximo 8000×8000 pixels.");
                }
                return reader.read(0);
            } finally {
                reader.dispose();
            }
        }
    }

    private static int orientation(byte[] bytes) {
        try {
            Metadata metadata = ImageMetadataReader.readMetadata(new ByteArrayInputStream(bytes));
            ExifIFD0Directory exif = metadata.getFirstDirectoryOfType(ExifIFD0Directory.class);
            return exif != null && exif.containsTag(ExifIFD0Directory.TAG_ORIENTATION)
                    ? exif.getInt(ExifIFD0Directory.TAG_ORIENTATION)
                    : 1;
        } catch (Exception e) {
            // No or broken metadata: as stored
            return 1;
        }
    }

    // EXIF orientations 2 to 8: mirrors and quarter turns that show the photo upright
    private static BufferedImage orient(BufferedImage source, int orientation) {
        int w = source.getWidth();
        int h = source.getHeight();
        AffineTransform transform = switch (orientation) {
            case 2 -> new AffineTransform(-1, 0, 0, 1, w, 0);
            case 3 -> new AffineTransform(-1, 0, 0, -1, w, h);
            case 4 -> new AffineTransform(1, 0, 0, -1, 0, h);
            case 5 -> new AffineTransform(0, 1, 1, 0, 0, 0);
            case 6 -> new AffineTransform(0, 1, -1, 0, h, 0);
            case 7 -> new AffineTransform(0, -1, -1, 0, h, w);
            case 8 -> new AffineTransform(0, -1, 1, 0, 0, w);
            default -> null;
        };
        if (transform == null) {
            return source;
        }
        boolean turned = orientation >= 5;
        BufferedImage target = new BufferedImage(turned ? h : w, turned ? w : h, imageType(source.getColorModel().hasAlpha()));
        Graphics2D graphics = target.createGraphics();
        try {
            graphics.drawImage(source, transform, null);
        } finally {
            graphics.dispose();
        }
        return target;
    }

    /**
     * Fits the longest side in maxSide (never enlarging) and converts to RGB or ARGB, which
     * also drops CMYK, gray and indexed color models. Halves first, so a big reduction keeps
     * the detail a single bicubic pass would lose.
     */
    private static BufferedImage scale(BufferedImage source, int maxSide, boolean alpha) {
        int longest = Math.max(source.getWidth(), source.getHeight());
        double ratio = Math.min(1.0, (double) maxSide / longest);
        int targetWidth = Math.max(1, (int) Math.round(source.getWidth() * ratio));
        int targetHeight = Math.max(1, (int) Math.round(source.getHeight() * ratio));

        BufferedImage current = source;
        int width = source.getWidth();
        int height = source.getHeight();
        do {
            width = width / 2 >= targetWidth ? width / 2 : targetWidth;
            height = height / 2 >= targetHeight ? height / 2 : targetHeight;
            current = draw(current, width, height, alpha);
        } while (width != targetWidth || height != targetHeight);
        return current;
    }

    private static BufferedImage draw(BufferedImage source, int width, int height, boolean alpha) {
        BufferedImage target = new BufferedImage(width, height, imageType(alpha));
        Graphics2D graphics = target.createGraphics();
        try {
            graphics.setRenderingHint(RenderingHints.KEY_INTERPOLATION, RenderingHints.VALUE_INTERPOLATION_BICUBIC);
            graphics.setRenderingHint(RenderingHints.KEY_RENDERING, RenderingHints.VALUE_RENDER_QUALITY);
            graphics.drawImage(source, 0, 0, width, height, null);
        } finally {
            graphics.dispose();
        }
        return target;
    }

    private static int imageType(boolean alpha) {
        return alpha ? BufferedImage.TYPE_INT_ARGB : BufferedImage.TYPE_INT_RGB;
    }

    private static byte[] jpeg(BufferedImage image) throws IOException {
        ImageWriter writer = ImageIO.getImageWritersByFormatName("jpeg").next();
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        try (ImageOutputStream output = ImageIO.createImageOutputStream(bytes)) {
            writer.setOutput(output);
            ImageWriteParam param = writer.getDefaultWriteParam();
            param.setCompressionMode(ImageWriteParam.MODE_EXPLICIT);
            param.setCompressionQuality(JPEG_QUALITY);
            writer.write(null, new IIOImage(image, null, null), param);
        } finally {
            writer.dispose();
        }
        return bytes.toByteArray();
    }

    private static byte[] png(BufferedImage image) throws IOException {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        ImageIO.write(image, "png", bytes);
        return bytes.toByteArray();
    }

    private static boolean isJpeg(byte[] bytes) {
        return startsWith(bytes, 0, new byte[] { (byte) 0xFF, (byte) 0xD8, (byte) 0xFF });
    }

    private static boolean isPng(byte[] bytes) {
        return startsWith(bytes, 0, new byte[] { (byte) 0x89, 'P', 'N', 'G', '\r', '\n', 0x1A, '\n' });
    }

    private static boolean isWebp(byte[] bytes) {
        return startsWith(bytes, 0, new byte[] { 'R', 'I', 'F', 'F' }) && startsWith(bytes, 8, new byte[] { 'W', 'E', 'B', 'P' });
    }

    private static boolean startsWith(byte[] bytes, int offset, byte[] prefix) {
        return bytes.length >= offset + prefix.length
                && Arrays.equals(bytes, offset, offset + prefix.length, prefix, 0, prefix.length);
    }

    private static CustomProblem invalid() {
        return CustomProblem.validation("file", "Imagem inválida ou corrompida.");
    }
}
