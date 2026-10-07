import { useForm } from "@refinedev/react-hook-form";

import { Box, InputAdornment, TextField } from "@mui/material";
import { Create } from "@refinedev/mui";

import type { Color } from "../../models";
import { fieldErrorMessage } from "../../utils/form";

export const ColorCreate = () => {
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
          label="Name"
          {...register("name", { required: "Name is required" })}
          error={!!errors.name}
          helperText={fieldErrorMessage(errors.name)}
        />
        <TextField
          label="RGB"
          placeholder="#RRGGBB"
          {...register("rgb", {
            required: "RGB color is required",
            pattern: {
              value: /^#[0-9a-fA-F]{6}$/,
              message: "Use the #RRGGBB format",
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
                  aria-label="Pick a color"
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