import { useRef, useState } from "react";
import { useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Box, Button, Card, CardContent, IconButton, Stack, Tooltip, Typography } from "@mui/material";
import { AddPhotoAlternateOutlined, ArrowBack, ArrowForward, DeleteOutline, UploadOutlined } from "@mui/icons-material";

import { request, uploadImage } from "../dataProvider";

// The same limits as the API (02 §9.3), checked here to fail before the upload
const ACCEPT = "image/jpeg,image/png,image/webp";
const MAX_BYTES = 10 * 1024 * 1024;

function useImageAction(onChanged: () => unknown) {
  const { t } = useTranslation();
  const { open } = useNotification();
  const [busy, setBusy] = useState(false);
  const run = async (action: () => Promise<unknown>, success: string) => {
    setBusy(true);
    try {
      await action();
      await onChanged();
      open?.({ type: "success", message: success });
    } catch (error) {
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };
  const checked = (file: File | undefined): File | null => {
    if (!file) return null;
    if (file.size > MAX_BYTES) {
      open?.({ type: "error", message: t("profile.imageTooLarge") });
      return null;
    }
    return file;
  };
  return { busy, run, checked };
}

type ImageUploadProps = {
  /** PUT/DELETE of the image, e.g. /products/{id}/image. */
  path: string;
  imageUrl: string | null | undefined;
  title?: string;
  disabled?: boolean;
  onChanged: () => unknown;
};

/** The main image of a record (05 §8). */
export const ImageUpload = ({ path, imageUrl, title, disabled, onChanged }: ImageUploadProps) => {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const { busy, run, checked } = useImageAction(onChanged);

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6" sx={{ mb: 2 }}>
          {title ?? t("images.image")}
        </Typography>
        <Stack direction={{ xs: "column", sm: "row" }} spacing={2} alignItems={{ sm: "center" }}>
          <Box
            sx={{ width: 120, height: 120, borderRadius: 2, bgcolor: "action.hover", display: "flex", alignItems: "center", justifyContent: "center", overflow: "hidden" }}
          >
            {imageUrl ? (
              <Box component="img" src={imageUrl} alt="" sx={{ width: "100%", height: "100%", objectFit: "cover" }} />
            ) : (
              <AddPhotoAlternateOutlined color="disabled" fontSize="large" />
            )}
          </Box>
          <Box>
            <Stack direction="row" spacing={1}>
              <Button variant="outlined" startIcon={<UploadOutlined />} disabled={busy || disabled} onClick={() => input.current?.click()}>
                {imageUrl ? t("profile.replace") : t("profile.upload")}
              </Button>
              {imageUrl && (
                <Button color="error" startIcon={<DeleteOutline />} disabled={busy || disabled}
                  onClick={() => void run(() => request(path, { method: "DELETE" }), t("images.removed"))}>
                  {t("profile.remove")}
                </Button>
              )}
            </Stack>
            <Typography variant="caption" color="text.secondary" sx={{ display: "block", mt: 1 }}>
              {t("profile.imageHelp")}
            </Typography>
          </Box>
          <input ref={input} type="file" accept={ACCEPT} hidden
            onChange={(event) => {
              const file = checked(event.target.files?.[0]);
              event.target.value = "";
              if (file) void run(() => uploadImage(path, file), t("images.updated"));
            }} />
        </Stack>
      </CardContent>
    </Card>
  );
};

interface GalleryImage {
  id: string;
  url: string;
  thumbUrl: string | null;
}

type GalleryUploadProps = {
  /** /products/{id}/images */
  path: string;
  images: GalleryImage[];
  disabled?: boolean;
  onChanged: () => unknown;
};

/** Product gallery: add, remove and reorder (05 §7). */
export const GalleryUpload = ({ path, images, disabled, onChanged }: GalleryUploadProps) => {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const { busy, run, checked } = useImageAction(onChanged);

  const add = (file: File) => {
    const body = new FormData();
    body.append("file", file);
    return request(path, { method: "POST", body });
  };
  const move = (index: number, offset: number) => {
    const ids = images.map((image) => image.id);
    const [moved] = ids.splice(index, 1);
    ids.splice(index + offset, 0, moved);
    return run(() => request(`${path}/order`, { method: "PUT", body: JSON.stringify({ imageIds: ids }) }), t("images.reordered"));
  };

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 2 }}>
          <Typography variant="h6">{t("images.gallery")}</Typography>
          <Button variant="outlined" startIcon={<UploadOutlined />} disabled={busy || disabled} onClick={() => input.current?.click()}>
            {t("images.add")}
          </Button>
        </Stack>
        {images.length === 0 && (
          <Typography variant="body2" color="text.secondary">
            {t("images.empty")}
          </Typography>
        )}
        <Box sx={{ display: "flex", flexWrap: "wrap", gap: 2 }}>
          {images.map((image, index) => (
            <Box key={image.id} sx={{ width: 120 }}>
              <Box component="img" src={image.thumbUrl ?? image.url} alt=""
                sx={{ width: 120, height: 120, objectFit: "cover", borderRadius: 2, display: "block" }} />
              <Stack direction="row" justifyContent="center">
                <Tooltip title={t("images.moveLeft")}>
                  <span>
                    <IconButton size="small" disabled={busy || disabled || index === 0} onClick={() => void move(index, -1)}>
                      <ArrowBack fontSize="small" />
                    </IconButton>
                  </span>
                </Tooltip>
                <Tooltip title={t("profile.remove")}>
                  <span>
                    <IconButton size="small" color="error" disabled={busy || disabled}
                      onClick={() => void run(() => request(`${path}/${image.id}`, { method: "DELETE" }), t("images.removed"))}>
                      <DeleteOutline fontSize="small" />
                    </IconButton>
                  </span>
                </Tooltip>
                <Tooltip title={t("images.moveRight")}>
                  <span>
                    <IconButton size="small" disabled={busy || disabled || index === images.length - 1} onClick={() => void move(index, 1)}>
                      <ArrowForward fontSize="small" />
                    </IconButton>
                  </span>
                </Tooltip>
              </Stack>
            </Box>
          ))}
        </Box>
        <input ref={input} type="file" accept={ACCEPT} hidden
          onChange={(event) => {
            const file = checked(event.target.files?.[0]);
            event.target.value = "";
            if (file) void run(() => add(file), t("images.updated"));
          }} />
      </CardContent>
    </Card>
  );
};
