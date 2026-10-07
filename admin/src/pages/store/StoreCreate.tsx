import { useForm } from "@refinedev/react-hook-form";

import { Box, TextField } from "@mui/material";
import { Create } from "@refinedev/mui";

import type { Store } from "../../models";
import { fieldErrorMessage } from "../../utils/form";

export const StoreCreate = () => {
  const {
    saveButtonProps,
    register,
    formState: { errors },
  } = useForm<Store>();

  return (
    <Create saveButtonProps={saveButtonProps}>
      <Box sx={{ display: "flex", flexDirection: "column", gap: 2, maxWidth: 480 }}>
        <TextField
          label="Name"
          {...register("name", { required: "Name is required" })}
          error={!!errors.name}
          helperText={fieldErrorMessage(errors.name)}
        />
        <TextField
          label="CNPJ"
          error={!!errors.cnpj}
          helperText={fieldErrorMessage(errors.cnpj) ?? "14 digits"}
          {...register("cnpj", {
            required: "CNPJ is required",
            setValueAs: (value) => String(value ?? "").replace(/\D/g, ""),
            validate: (value) =>
              /^\d{14}$/.test(String(value ?? "")) || "CNPJ must have exactly 14 digits",
          })}
          InputProps={{
            inputProps: { maxLength: 14, inputMode: "numeric" },
          }}
        />
      </Box>
    </Create>
  );
};