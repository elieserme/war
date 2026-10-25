import { useTranslation } from "react-i18next";
import { type Control, Controller, type FieldValues, useFieldArray, useWatch } from "react-hook-form";

import {
  Box,
  Button,
  Checkbox,
  FormControlLabel,
  Grid,
  IconButton,
  Stack,
  TextField,
  Tooltip,
  Typography,
} from "@mui/material";
import { Add, DeleteOutline } from "@mui/icons-material";

import { DecimalInput } from "../components/inputs/DecimalInput";
import { RefSelect } from "../components/inputs/RefSelect";
import { EnumSelect, TagsInput, UserSelect } from "../components/inputs/Selects";
import { SignaturePad } from "../components/inputs/SignaturePad";
import { MaskedTextField } from "../components/MaskedTextField";
import { instantInput } from "../format";
import { isValidCnpj, normalizeCnpj } from "../shared/documents";
import { fieldErrorMessage } from "../utils/form";
import type { FieldDef, Values } from "./types";

/** The label of a field: its own key, the resource's `{scope}.{name}`, or the common `fields.{name}`. */
export function useFieldLabel(scope: string): (field: Pick<FieldDef, "name" | "label">) => string {
  const { t } = useTranslation();
  return (field) => (field.label ? t(field.label) : t([`${scope}.${field.name}`, `fields.${field.name}`]));
}

const DECIMAL_KINDS = { money: "money", percent: "percent", quantity: "quantity", decimal: "decimal", integer: "integer" } as const;

// A path of the form values, e.g. "items.0.quantity"
const errorAt = (errors: unknown, path: string): unknown =>
  path.split(".").reduce<unknown>((node, key) => (node && typeof node === "object" ? (node as Record<string, unknown>)[key] : undefined), errors);

type FormFieldsProps = {
  fields: FieldDef[];
  control: Control<FieldValues>;
  errors: unknown;
  /** Key of the labels, e.g. "partners.fields". */
  scope: string;
  /** Path of these fields in the form, e.g. "items.0." for the fields of an item. */
  prefix?: string;
  /** The record already exists (fields only set on create are read-only). */
  editing?: boolean;
  dense?: boolean;
};

/** The inputs of a list of fields, in a 12-column grid. */
export const FormFields = ({ fields, control, errors, scope, prefix = "", editing, dense }: FormFieldsProps) => {
  const values = useWatch({ control }) as Values;
  const local = prefix ? (errorAt(values, prefix.slice(0, -1)) as Values | undefined) ?? {} : values;
  const visible = fields.filter((field) => !field.readOnly && !field.hideInForm && (!field.visible || field.visible(local)));

  return (
    <Grid container spacing={dense ? 1 : 2}>
      {visible.map((field) => (
        <Grid item key={field.name} xs={12} sm={field.type === "array" ? 12 : (field.width ?? 6)}>
          <FieldInput field={field} control={control} errors={errors} scope={scope} prefix={prefix} editing={editing} />
        </Grid>
      ))}
    </Grid>
  );
};

type FieldInputProps = Omit<FormFieldsProps, "fields"> & { field: FieldDef };

export const FieldInput = ({ field, control, errors, scope, prefix = "", editing }: FieldInputProps) => {
  const { t } = useTranslation();
  const labelOf = useFieldLabel(scope);
  const name = `${prefix}${field.name}`;
  const label = labelOf(field);
  const error = errorAt(errors, name);
  const helperText = fieldErrorMessage(error) ?? (field.help ? t(field.help) : undefined);
  const disabled = editing && field.createOnly;

  if (field.type === "array") {
    return <ArrayInput field={field} control={control} errors={errors} scope={scope} prefix={prefix} editing={editing} />;
  }

  const rules = {
    required: field.required && field.type !== "boolean" ? t("inputs.required", { field: label }) : undefined,
    validate:
      field.type === "cnpj"
        ? (value: unknown) => !value || isValidCnpj(normalizeCnpj(String(value))) || t("documents.invalidCnpj")
        : undefined,
  };

  return (
    <Controller
      name={name}
      control={control}
      rules={rules}
      render={({ field: input }) => {
        const common = { label, required: field.required, error: !!error, helperText, fullWidth: true, disabled };
        switch (field.type) {
          case "textarea":
            return <TextField {...common} multiline minRows={3} value={input.value ?? ""} onChange={(e) => input.onChange(e.target.value || null)} inputRef={input.ref} />;
          case "money":
          case "percent":
          case "quantity":
          case "decimal":
          case "integer":
            return (
              <DecimalInput {...common} kind={DECIMAL_KINDS[field.type]} value={input.value as string | null}
                onChange={(value) => input.onChange(field.type === "integer" && value !== null ? Number(value) : value)} onBlur={input.onBlur} />
            );
          case "boolean":
            return (
              <FormControlLabel disabled={disabled} label={label}
                control={<Checkbox checked={!!input.value} onChange={(e) => input.onChange(e.target.checked)} />} />
            );
          case "date":
            return <TextField {...common} type="date" InputLabelProps={{ shrink: true }} value={input.value ?? ""} onChange={(e) => input.onChange(e.target.value || null)} />;
          case "datetime":
            return (
              <TextField {...common} type="datetime-local" InputLabelProps={{ shrink: true }} value={instantInput(input.value)}
                onChange={(e) => input.onChange(e.target.value ? new Date(e.target.value).toISOString() : null)} />
            );
          case "enum":
            return (
              <EnumSelect {...common} enumName={field.enumName ?? field.name} only={field.enumOnly} options={field.options} value={input.value as string}
                emptyLabel={field.required ? undefined : t("inputs.none")} onChange={input.onChange} />
            );
          case "ref":
            return (
              <RefSelect resource={field.ref ?? ""} label={label} required={field.required} error={!!error} helperText={helperText}
                disabled={disabled} optionLabel={field.refLabel} filters={field.refFilters} value={input.value as string}
                onChange={(id) => input.onChange(id)} />
            );
          case "user":
            return <UserSelect label={label} required={field.required} error={!!error} helperText={helperText} value={input.value as string} onChange={input.onChange} />;
          case "tags":
            return <TagsInput label={label} helperText={helperText} value={input.value as string[]} onChange={input.onChange} />;
          case "phone":
          case "cep":
            return (
              <MaskedTextField {...common} kind={field.type} name={input.name} value={input.value as string}
                onChange={(value) => input.onChange(value || null)} onBlur={input.onBlur} inputRef={input.ref} />
            );
          case "cnpj":
            return (
              <MaskedTextField {...common} kind="cnpj" name={input.name} value={input.value as string}
                onChange={(value) => input.onChange(value || null)} onBlur={input.onBlur} inputRef={input.ref} />
            );
          case "document":
            return (
              <TextField {...common} value={input.value ?? ""} inputProps={{ maxLength: 18 }}
                onChange={(e) => input.onChange(e.target.value.replace(/[^0-9A-Za-z]/g, "").toUpperCase() || null)} />
            );
          case "color":
            return <TextField {...common} type="color" value={input.value || "#2563eb"} onChange={(e) => input.onChange(e.target.value)} />;
          case "signature":
            return <SignaturePad label={label} onChange={input.onChange} />;
          default:
            return <TextField {...common} value={input.value ?? ""} onChange={(e) => input.onChange(e.target.value === "" ? null : e.target.value)} onBlur={input.onBlur} inputRef={input.ref} />;
        }
      }}
    />
  );
};

/** A nested collection (addresses, items, installments): one row of inputs per item. */
const ArrayInput = ({ field, control, errors, scope, prefix = "", editing }: FieldInputProps) => {
  const { t } = useTranslation();
  const labelOf = useFieldLabel(scope);
  const name = `${prefix}${field.name}`;
  const { fields: items, append, remove } = useFieldArray({ control, name });
  const itemScope = `${scope.replace(/\.fields$/, "")}.${field.name}`;
  const message = fieldErrorMessage(errorAt(errors, name));

  return (
    <Box>
      <Stack direction="row" alignItems="center" justifyContent="space-between" sx={{ mb: 1 }}>
        <Typography variant="subtitle1" fontWeight={600}>
          {labelOf(field)}
        </Typography>
        <Button size="small" startIcon={<Add />} onClick={() => append(field.newItem?.() ?? {})}>
          {t("inputs.addItem")}
        </Button>
      </Stack>
      {message && (
        <Typography variant="caption" color="error" sx={{ display: "block", mb: 1 }}>
          {message}
        </Typography>
      )}
      <Stack spacing={1.5}>
        {items.map((item, index) => (
          <Stack key={item.id} direction="row" spacing={1} alignItems="flex-start"
            sx={{ p: 1.5, border: 1, borderColor: "divider", borderRadius: 2 }}>
            <Typography variant="caption" color="text.secondary" sx={{ mt: 1, minWidth: 20 }}>
              {index + 1}
            </Typography>
            <Box sx={{ flex: 1 }}>
              <FormFields fields={field.fields ?? []} control={control} errors={errors} scope={itemScope}
                prefix={`${name}.${index}.`} editing={editing} dense />
            </Box>
            <Tooltip title={t("inputs.removeItem")}>
              <IconButton onClick={() => remove(index)}>
                <DeleteOutline fontSize="small" />
              </IconButton>
            </Tooltip>
          </Stack>
        ))}
        {items.length === 0 && (
          <Typography variant="body2" color="text.secondary">
            {t("inputs.noItems")}
          </Typography>
        )}
      </Stack>
    </Box>
  );
};
