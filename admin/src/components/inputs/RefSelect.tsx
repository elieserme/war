import { useEffect, useMemo, useState } from "react";
import { type BaseRecord, type CrudFilter, useList, useOne } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Autocomplete, TextField } from "@mui/material";

type RefSelectProps = {
  resource: string;
  value: string | null | undefined;
  onChange: (id: string | null, record: BaseRecord | null) => void;
  label: string;
  /** How a record is shown; the name by default. */
  optionLabel?: (record: BaseRecord) => string;
  /** Fixed filters of the list, e.g. only active records. */
  filters?: CrudFilter[];
  required?: boolean;
  disabled?: boolean;
  error?: boolean;
  helperText?: string;
  size?: "small" | "medium";
};

export const defaultLabel = (record: BaseRecord): string => {
  const parts = [record.code ?? record.sku, record.name ?? record.description].filter(Boolean);
  return parts.length ? parts.join(" — ") : String(record.id ?? "");
};

/**
 * Escolha de um registro de outro recurso: busca na API pelo `q` enquanto se digita e
 * lê o registro escolhido pelo id, para mostrar o nome mesmo fora da primeira página.
 */
export const RefSelect = ({
  resource,
  value,
  onChange,
  label,
  optionLabel = defaultLabel,
  filters = [],
  required,
  disabled,
  error,
  helperText,
  size,
}: RefSelectProps) => {
  const { t } = useTranslation();
  const [input, setInput] = useState("");
  const [search, setSearch] = useState("");

  // The search waits for a pause in the typing
  useEffect(() => {
    const timer = setTimeout(() => setSearch(input), 300);
    return () => clearTimeout(timer);
  }, [input]);

  const list = useList({
    resource,
    pagination: { pageSize: 20 },
    filters: [...filters, ...(search ? [{ field: "q", operator: "eq" as const, value: search }] : [])],
    queryOptions: { enabled: !disabled },
    errorNotification: false,
  });
  const current = useOne({ resource, id: value ?? "", queryOptions: { enabled: !!value }, errorNotification: false });

  const options = useMemo(() => {
    const rows = list.data?.data ?? [];
    const selected = current.data?.data;
    return selected && !rows.some((row) => row.id === selected.id) ? [selected, ...rows] : rows;
  }, [list.data, current.data]);

  const selected = value ? (options.find((option) => option.id === value) ?? null) : null;

  return (
    <Autocomplete
      size={size}
      options={options}
      value={selected}
      disabled={disabled}
      loading={list.isFetching}
      // The API already filtered the rows
      filterOptions={(rows) => rows}
      getOptionLabel={(option) => optionLabel(option)}
      isOptionEqualToValue={(option, chosen) => option.id === chosen.id}
      onChange={(_event, option) => onChange(option ? String(option.id) : null, option ?? null)}
      onInputChange={(_event, text, reason) => {
        if (reason === "input") setInput(text);
        if (reason === "clear") setInput("");
      }}
      noOptionsText={t("inputs.noOptions")}
      loadingText={t("loading")}
      renderInput={(params) => (
        <TextField {...params} label={label} required={required} error={error} helperText={helperText} />
      )}
    />
  );
};
