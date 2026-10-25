import type { ReactNode } from "react";
import { type BaseRecord, useOne } from "@refinedev/core";
import { Link } from "react-router-dom";

import { Box, Chip, Link as MuiLink } from "@mui/material";

import { defaultLabel } from "../components/inputs/RefSelect";
import { STATUS_COLORS, useEnumLabel } from "../enums";
import {
  formatBoolean,
  formatCep,
  formatDate,
  formatDateTime,
  formatInteger,
  formatMoney,
  formatPercent,
  formatPhone,
  formatQuantity,
} from "../format";
import { useUserName } from "../history";
import { formatCnpj } from "../shared/documents";
import type { FieldDef, FieldType } from "./types";

/** Route of the detail of a record of a resource, when the panel has one. */
export const SHOW_ROUTES: Record<string, string> = {};

/** The name of a record of another resource, linked to its detail. */
export const RefName = ({ resource, id, label = defaultLabel }: { resource: string; id: unknown; label?: (record: BaseRecord) => string }) => {
  const { data } = useOne({ resource, id: String(id ?? ""), queryOptions: { enabled: !!id, staleTime: 60_000 }, errorNotification: false });
  if (!id) return <>—</>;
  const text = data?.data ? label(data.data) : "…";
  const route = SHOW_ROUTES[resource];
  return route ? (
    <MuiLink component={Link} to={`${route}/show/${id}`} underline="hover" onClick={(event) => event.stopPropagation()}>
      {text}
    </MuiLink>
  ) : (
    <>{text}</>
  );
};

export const UserName = ({ id }: { id: unknown }) => {
  const userName = useUserName();
  return <>{id ? userName(String(id)) : "—"}</>;
};

export const EnumChip = ({ enumName, value }: { enumName: string; value: unknown }) => {
  const label = useEnumLabel();
  if (value === null || value === undefined || value === "") return <>—</>;
  return <Chip size="small" label={label(enumName, value)} color={STATUS_COLORS[String(value)] ?? "default"} variant="outlined" />;
};

const EnumText = ({ enumName, value }: { enumName: string; value: unknown }) => <>{useEnumLabel()(enumName, value)}</>;

type Displayable = Pick<FieldDef, "type" | "enumName" | "name" | "ref" | "refLabel">;

/** A value as shown in the lists and the details, by the type of its field. */
export function displayValue(field: Displayable, value: unknown): ReactNode {
  const type: FieldType = field.type;
  switch (type) {
    case "money":
      return formatMoney(value);
    case "percent":
      return formatPercent(value);
    case "quantity":
    case "decimal":
      return formatQuantity(value);
    case "integer":
      return formatInteger(value);
    case "boolean":
      return formatBoolean(value);
    case "date":
      return formatDate(value);
    case "datetime":
      return formatDateTime(value);
    case "enum": {
      const enumName = field.enumName ?? field.name;
      return /status$/i.test(enumName) ? <EnumChip enumName={enumName} value={value} /> : <EnumText enumName={enumName} value={value} />;
    }
    case "ref":
      return <RefName resource={field.ref ?? ""} id={value} label={field.refLabel} />;
    case "user":
      return <UserName id={value} />;
    case "phone":
      return value ? formatPhone(value) : "—";
    case "cep":
      return value ? formatCep(value) : "—";
    case "cnpj":
    case "document":
      return value ? formatCnpj(String(value)) : "—";
    case "tags":
      return Array.isArray(value) && value.length ? (
        <Box sx={{ display: "flex", gap: 0.5, flexWrap: "wrap" }}>
          {value.map((tag) => (
            <Chip key={String(tag)} size="small" label={String(tag)} />
          ))}
        </Box>
      ) : (
        "—"
      );
    case "color":
      return value ? <Box sx={{ width: 20, height: 20, borderRadius: 1, bgcolor: String(value), border: 1, borderColor: "divider" }} /> : "—";
    default:
      return value === null || value === undefined || value === "" ? "—" : String(value);
  }
}
