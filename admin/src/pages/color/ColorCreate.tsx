import { useForm } from "@refinedev/react-hook-form";
import { useTranslation } from "react-i18next";

import { Box, InputAdornment, TextField } from "@mui/material";
import { Create } from "@refinedev/mui";

import type { Color } from "../../models";
import { fieldErrorMessage } from "../../utils/form";

export const ColorCreate = () => {
  const { t } = useTranslation();
  const {
    saveButtonProps,
    register,
    watch,
    setValue,
    formState: { errors },
  } = useForm<Color>();

  const rgb = watch("rgb");
  const preview = /^#[0-9a-fA-F]{6}$/.test(rgb ?? "") ? rgb : "#000000";

  return (
    <Create saveButtonProps={saveButtonProps}>
      <Box sx={{ display: "flex", flexDirection: "column", gap: 2, maxWidth: 480 }}>
        <TextField
          label={t("colors.fields.name")}
          {...register("name", { required: t("common.requiredName") })}
          error={!!errors.name}
          helperText={fieldErrorMessage(errors.name)}
        />
        <TextField
          label={t("colors.fields.rgb")}
          placeholder="#RRGGBB"
          {...register("rgb", {
            required: t("colors.errors.requiredRgb"),
            pattern: {
              value: /^#[0-9a-fA-F]{6}$/,
              message: t("colors.errors.formatRgb"),
            },
          })}
          error={!!errors.rgb}
          helperText={fieldErrorMessage(errors.rgb)}
          InputProps={{
            startAdornment: (
              <InputAdornment position="start">
                <Box
                  sx={{
                    width: 20,
                    height: 20,
                    borderRadius: 0.75,
                    border: "1px solid",
                    borderColor: "divider",
                    bgcolor: preview,
                  }}
                />
              </InputAdornment>
            ),
            endAdornment: (
              <InputAdornment position="end">
                <input
                  type="color"
                  aria-label={t("colors.pickColor")}
                  value={preview}
                  onChange={(event) => setValue("rgb", event.target.value.toUpperCase())}
                  style={{ width: 40, height: 28, padding: 0, border: "none", background: "none", cursor: "pointer" }}
                />
              </InputAdornment>
            ),
          }}
        />
      </Box>
    </Create>
  );
};