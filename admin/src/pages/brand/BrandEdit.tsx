import { useEffect } from "react";
import { useTranslation } from "react-i18next";
import { useFieldArray } from "react-hook-form";
import { useForm } from "@refinedev/react-hook-form";

import { Box, Button, IconButton, Stack, TextField, Typography } from "@mui/material";
import { Edit } from "@refinedev/mui";
import { Add, DeleteOutline } from "@mui/icons-material";

import type { Brand } from "../../models";
import { arrayFieldErrorMessage, fieldErrorMessage } from "../../utils/form";

export const BrandEdit = () => {
  const { t } = useTranslation();
  const {
    saveButtonProps,
    register,
    control,
    reset,
    refineCore,
    formState: { errors },
  } = useForm<Brand>({
    defaultValues: { name: "", models: [] },
  });

  const { fields, append, remove } = useFieldArray({ control, name: "models" });

  const record = refineCore.query?.data?.data as Brand | undefined;

  // `@refinedev/react-hook-form` only copies fields that already exist in the
  // form, so the nested `models` collection is loaded explicitly.
  useEffect(() => {
    if (record) {
      reset({ name: record.name ?? "", models: record.models ?? [] });
    }
  }, [record, reset]);

  return (
    <Edit saveButtonProps={saveButtonProps}>
      <Box sx={{ display: "flex", flexDirection: "column", gap: 2, maxWidth: 560 }}>
        <TextField
          label={t("brands.fields.name")}
          {...register("name", { required: t("common.requiredName") })}
          error={!!errors.name}
          helperText={fieldErrorMessage(errors.name)}
        />

        <Box>
          <Stack direction="row" alignItems="center" justifyContent="space-between" sx={{ mb: 1 }}>
            <Typography variant="subtitle2">{t("brands.fields.models")}</Typography>
            <Button size="small" startIcon={<Add />} onClick={() => append({ name: "" })}>
              {t("brands.addModel")}
            </Button>
          </Stack>

          <Stack spacing={1.5}>
            {fields.map((field, index) => {
              const modelNameError = arrayFieldErrorMessage(errors.models, index, "name");
              return (
                <Stack key={field.id} direction="row" spacing={1} alignItems="flex-start">
                  <TextField
                    label={t("brands.model", { number: index + 1 })}
                    fullWidth
                    {...register(`models.${index}.name` as const, {
                      required: t("brands.errors.requiredModel"),
                    })}
                    error={!!modelNameError}
                    helperText={modelNameError}
                  />
                  <IconButton
                    aria-label={t("brands.removeModel")}
                    onClick={() => remove(index)}
                    sx={{ mt: 0.5 }}
                  >
                    <DeleteOutline fontSize="small" />
                  </IconButton>
                </Stack>
              );
            })}
            {fields.length === 0 && (
              <Typography variant="body2" color="text.secondary">
                {t("brands.noModelsYet")}
              </Typography>
            )}
          </Stack>
        </Box>
      </Box>
    </Edit>
  );
};