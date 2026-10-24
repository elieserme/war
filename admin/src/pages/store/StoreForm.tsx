import { type Control, Controller, type FieldErrors, type UseFormRegister } from "react-hook-form";
import { useTranslation } from "react-i18next";

import { Box, TextField } from "@mui/material";

import { MaskedTextField } from "../../components/MaskedTextField";
import type { Store } from "../../models";
import { isValidCnpj } from "../../shared/documents";
import { fieldErrorMessage } from "../../utils/form";

type StoreFormProps = {
  register: UseFormRegister<Store>;
  control: Control<Store>;
  errors: FieldErrors<Store>;
};

/** Campos da loja, iguais no create e no edit. O CNPJ é opcional. */
export const StoreForm = ({ register, control, errors }: StoreFormProps) => {
  const { t } = useTranslation();

  return (
    <Box sx={{ display: "flex", flexDirection: "column", gap: 2, maxWidth: 480 }}>
      <TextField
        label={t("stores.fields.name")}
        {...register("name", { required: t("common.requiredName") })}
        error={!!errors.name}
        helperText={fieldErrorMessage(errors.name)}
      />
      <Controller
        name="cnpj"
        control={control}
        rules={{ validate: (value) => !value || isValidCnpj(value) || t("documents.invalidCnpj") }}
        render={({ field }) => (
          <MaskedTextField
            kind="cnpj"
            label={t("stores.fields.cnpj")}
            name={field.name}
            value={field.value}
            // Empty is sent as null: the API keeps no CNPJ
            onChange={(value) => field.onChange(value || null)}
            onBlur={field.onBlur}
            inputRef={field.ref}
            error={!!errors.cnpj}
            helperText={fieldErrorMessage(errors.cnpj) ?? t("stores.cnpjHelp")}
          />
        )}
      />
    </Box>
  );
};
