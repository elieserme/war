import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useGetIdentity, useInvalidateAuthStore, useNotification } from "@refinedev/core";

import { Avatar, Box, Button, Card, CardContent, Skeleton, Stack, Typography } from "@mui/material";
import { DeleteOutline, UploadOutlined } from "@mui/icons-material";

import { type Identity, can, forgetSession } from "../../authProvider";
import { request, uploadImage } from "../../dataProvider";

// The same limits as the API (02 §9.3), checked here to fail before the upload
const ACCEPT = "image/jpeg,image/png,image/webp";
const MAX_BYTES = 10 * 1024 * 1024;

type ImageCardProps = {
  title: string;
  description: string;
  /** Messages after an upload and a removal. */
  updated: string;
  removed: string;
  imageUrl: string | null | undefined;
  fallback: string;
  variant: "circular" | "rounded";
  path: string;
  disabled?: boolean;
  disabledReason?: string;
};

const ImageCard = ({ title, description, updated, removed, imageUrl, fallback, variant, path, disabled, disabledReason }: ImageCardProps) => {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const [busy, setBusy] = useState(false);
  const invalidateAuth = useInvalidateAuthStore();
  const { open } = useNotification();

  // Every change is followed by a new /auth/me, so the header and sider get the new URLs
  const run = async (action: () => Promise<unknown>, success: string) => {
    setBusy(true);
    try {
      await action();
      forgetSession();
      await invalidateAuth();
      open?.({ type: "success", message: success });
    } catch (error) {
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const onFile = (file: File | undefined) => {
    if (input.current) {
      input.current.value = "";
    }
    if (!file) {
      return;
    }
    if (file.size > MAX_BYTES) {
      open?.({ type: "error", message: t("profile.imageTooLarge") });
      return;
    }
    void run(() => uploadImage(path, file), updated);
  };

  return (
    <Card>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6">{title}</Typography>
        <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
          {description}
        </Typography>
        <Stack direction={{ xs: "column", sm: "row" }} spacing={3} alignItems={{ sm: "center" }}>
          <Avatar
            variant={variant}
            src={imageUrl ?? undefined}
            sx={{
              width: 120,
              height: 120,
              fontSize: 44,
              bgcolor: imageUrl ? "transparent" : "primary.main",
              "& img": { objectFit: variant === "rounded" ? "contain" : "cover" },
            }}
          >
            {fallback}
          </Avatar>
          <Stack spacing={1} alignItems="flex-start">
            <input ref={input} type="file" accept={ACCEPT} hidden onChange={(e) => onFile(e.target.files?.[0])} />
            <Stack direction="row" spacing={1}>
              <Button
                variant="contained"
                startIcon={<UploadOutlined />}
                disabled={disabled || busy}
                onClick={() => input.current?.click()}
              >
                {imageUrl ? t("profile.replace") : t("profile.upload")}
              </Button>
              {imageUrl && (
                <Button
                  color="error"
                  startIcon={<DeleteOutline />}
                  disabled={disabled || busy}
                  onClick={() => void run(() => request(path, { method: "DELETE" }), removed)}
                >
                  {t("profile.remove")}
                </Button>
              )}
            </Stack>
            <Typography variant="caption" color="text.secondary">
              {disabled ? disabledReason : t("profile.imageHelp")}
            </Typography>
          </Stack>
        </Stack>
      </CardContent>
    </Card>
  );
};

export const ProfilePage = () => {
  const { t } = useTranslation();
  const { data: identity, isLoading } = useGetIdentity<Identity>();

  if (isLoading || !identity) {
    return <Skeleton variant="rounded" height={240} />;
  }

  const company = identity.company;

  return (
    <Box>
      <Typography variant="h5" sx={{ mb: 1 }}>
        {t("profile.title")}
      </Typography>
      <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
        {identity.name} · {identity.email}
      </Typography>

      <Stack spacing={2} sx={{ maxWidth: 720 }}>
        <ImageCard
          title={t("profile.photo")}
          description={t("profile.photoDescription")}
          updated={t("profile.photoUpdated")}
          removed={t("profile.photoRemoved")}
          imageUrl={identity.avatarUrl}
          fallback={identity.name.charAt(0).toUpperCase()}
          variant="circular"
          path="/auth/me/avatar"
        />
        {company && (
          <ImageCard
            title={t("profile.logo")}
            description={t("profile.logoDescription", { company: company.tradeName })}
            updated={t("profile.logoUpdated")}
            removed={t("profile.logoRemoved")}
            imageUrl={company.logoUrl}
            fallback={company.tradeName.charAt(0).toUpperCase()}
            variant="rounded"
            path="/companies/current/logo"
            disabled={!can(identity, "company.update")}
            disabledReason={t("profile.logoDisabled")}
          />
        )}
      </Stack>
    </Box>
  );
};
