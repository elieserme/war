import { useTranslation } from "react-i18next";

import { Autocomplete, MenuItem, TextField, type TextFieldProps } from "@mui/material";

import { useEnums } from "../../enums";
import { useMembers } from "../../history";

type EnumSelectProps = Omit<TextFieldProps, "value" | "onChange" | "select"> & {
  /** Name of the enum in GET /enums. */
  enumName: string;
  value: string | number | null | undefined;
  onChange: (value: string | null) => void;
  /** Only these values, when not all of them apply. */
  only?: string[];
  /** Shows an empty option (no value, or "all" in a filter). */
  emptyLabel?: string;
  /** The values, when the enum is not one of GET /enums. */
  options?: { value: string; label: string }[];
};

export const EnumSelect = ({ enumName, value, onChange, only, emptyLabel, options: given, ...props }: EnumSelectProps) => {
  const enums = useEnums();
  const options = (given ?? enums[enumName] ?? []).filter((option) => !only || only.includes(option.value));
  const current = value === null || value === undefined ? "" : String(value);
  return (
    <TextField
      {...props}
      select
      value={options.some((option) => option.value === current) ? current : ""}
      onChange={(event) => onChange(event.target.value === "" ? null : event.target.value)}
    >
      {emptyLabel !== undefined && <MenuItem value="">{emptyLabel}</MenuItem>}
      {options.map((option) => (
        <MenuItem key={option.value} value={option.value}>
          {option.label}
        </MenuItem>
      ))}
    </TextField>
  );
};

type UserSelectProps = {
  value: string | null | undefined;
  onChange: (value: string | null) => void;
  label: string;
  required?: boolean;
  error?: boolean;
  helperText?: string;
  size?: "small" | "medium";
};

/** A member of the company (sellers, technicians, operators). */
export const UserSelect = ({ value, onChange, label, required, error, helperText, size }: UserSelectProps) => {
  const { t } = useTranslation();
  const members = useMembers();
  const options = [...members.entries()].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name));
  const selected = value ? (options.find((option) => option.id === value) ?? { id: value, name: t("history.anotherUser") }) : null;
  return (
    <Autocomplete
      size={size}
      options={options}
      value={selected}
      getOptionLabel={(option) => option.name}
      isOptionEqualToValue={(option, chosen) => option.id === chosen.id}
      onChange={(_event, option) => onChange(option?.id ?? null)}
      noOptionsText={t("inputs.noOptions")}
      renderInput={(params) => (
        <TextField {...params} label={label} required={required} error={error} helperText={helperText} />
      )}
    />
  );
};

type TagsInputProps = {
  value: string[] | null | undefined;
  onChange: (value: string[]) => void;
  label: string;
  helperText?: string;
};

/** Free tags: Enter adds one. */
export const TagsInput = ({ value, onChange, label, helperText }: TagsInputProps) => {
  const { t } = useTranslation();
  return (
    <Autocomplete
      multiple
      freeSolo
      size="small"
      options={[]}
      value={value ?? []}
      onChange={(_event, tags) => onChange((tags as string[]).map((tag) => tag.trim()).filter(Boolean))}
      renderInput={(params) => <TextField {...params} label={label} helperText={helperText ?? t("inputs.tagsHelp")} />}
    />
  );
};
