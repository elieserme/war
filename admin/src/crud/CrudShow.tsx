import type { ReactNode } from "react";
import { useShow } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Box, Card, CardContent, Grid, Stack, Table, TableBody, TableCell, TableHead, TableRow, Typography } from "@mui/material";
import { DeleteButton, EditButton, Show } from "@refinedev/mui";

import { HistoryPanel } from "../components/HistoryPanel";
import { permissionCode, useCan } from "../history";
import { ActionBar } from "./ActionBar";
import { displayValue } from "./display";
import { useFieldLabel } from "./FormFields";
import type { FieldDef, ResourceDef, Values } from "./types";

const NUMERIC = ["money", "quantity", "decimal", "integer", "percent"];

/** A labelled value of the detail. */
export const Detail = ({ label, children }: { label: string; children: ReactNode }) => (
  <Box>
    <Typography variant="caption" color="text.secondary">
      {label}
    </Typography>
    <Typography component="div" variant="body1" sx={{ whiteSpace: "pre-wrap", wordBreak: "break-word" }}>
      {children}
    </Typography>
  </Box>
);

/** The items of a nested collection as a table. */
export const ItemsTable = ({ field, items, scope }: { field: FieldDef; items: Values[]; scope: string }) => {
  const { t } = useTranslation();
  const labelOf = useFieldLabel(scope);
  const columns = (field.fields ?? []).filter((column) => !column.hideInShow && column.type !== "signature");
  return (
    <Box sx={{ overflowX: "auto" }}>
      <Table size="small">
        <TableHead>
          <TableRow>
            {columns.map((column) => (
              <TableCell key={column.name} align={NUMERIC.includes(column.type) ? "right" : "left"}>
                {labelOf(column)}
              </TableCell>
            ))}
          </TableRow>
        </TableHead>
        <TableBody>
          {items.map((item, index) => (
            <TableRow key={String(item.id ?? index)}>
              {columns.map((column) => (
                <TableCell key={column.name} align={NUMERIC.includes(column.type) ? "right" : "left"}>
                  {column.format ? column.format(item[column.name], item) : displayValue(column, item[column.name])}
                </TableCell>
              ))}
            </TableRow>
          ))}
          {items.length === 0 && (
            <TableRow>
              <TableCell colSpan={columns.length}>
                <Typography variant="body2" color="text.secondary">
                  {t("inputs.noItems")}
                </Typography>
              </TableCell>
            </TableRow>
          )}
        </TableBody>
      </Table>
    </Box>
  );
};

const allows = (rule: boolean | ((record: Values) => boolean) | undefined, record: Values) =>
  typeof rule === "function" ? rule(record) : rule !== false;

/** The detail of a record: its fields, nested collections, actions, extra cards and history. */
export const CrudShow = ({ def }: { def: ResourceDef }) => {
  const { t } = useTranslation();
  const labelOf = useFieldLabel(`${def.key}.fields`);
  const { query, showId } = useShow<Values>({ resource: def.name });
  const record = query.data?.data;
  const canUpdate = useCan(permissionCode(def.permission, "update"));
  const canDelete = useCan(permissionCode(def.permission, "delete"));
  const refresh = () => query.refetch();

  const shown = def.fields.filter(
    (field) => !field.hideInShow && field.type !== "signature" && (!field.visible || (record && field.visible(record))),
  );
  const plain = shown.filter((field) => field.type !== "array" && field.type !== "textarea");
  const long = shown.filter((field) => field.type === "textarea");
  const arrays = shown.filter((field) => field.type === "array");
  const title = record
    ? typeof def.titleField === "function"
      ? def.titleField(record)
      : String(record[def.titleField ?? "name"] ?? record.code ?? "")
    : "";

  return (
    <>
      <Show
        resource={def.name}
        isLoading={query.isLoading}
        title={`${t(`${def.key}.titles.show`)}${title ? ` ${title}` : ""}`}
        headerButtons={() => (
          <Box sx={{ display: "flex", gap: 1 }}>
            {record && canUpdate && def.canEdit !== false && allows(def.canEdit, record) && <EditButton resource={def.name} recordItemId={showId} />}
            {record && canDelete && def.canDelete !== false && allows(def.canDelete, record) && <DeleteButton resource={def.name} recordItemId={showId} />}
          </Box>
        )}
      >
        {record && (
          <Stack spacing={3}>
            <ActionBar def={def} record={record} refresh={refresh} />
            <Grid container spacing={2}>
              {plain.map((field) => (
                <Grid item key={field.name} xs={12} sm={6} md={4}>
                  <Detail label={labelOf(field)}>
                    {field.format ? field.format(record[field.name], record) : displayValue(field, record[field.name])}
                  </Detail>
                </Grid>
              ))}
            </Grid>
            {long
              .filter((field) => record[field.name])
              .map((field) => (
                <Detail key={field.name} label={labelOf(field)}>
                  {String(record[field.name])}
                </Detail>
              ))}
          </Stack>
        )}
      </Show>
      {record &&
        arrays.map((field) => (
          <Card key={field.name} sx={{ mt: 2 }}>
            <CardContent sx={{ p: 3 }}>
              <Typography variant="h6" sx={{ mb: 2 }}>
                {labelOf(field)}
              </Typography>
              {field.format ? (
                field.format(record[field.name], record)
              ) : (
                <ItemsTable field={field} items={(record[field.name] as Values[]) ?? []} scope={`${def.key}.${field.name}`} />
              )}
            </CardContent>
          </Card>
        ))}
      {record && def.showExtra?.(record, refresh)}
      {def.audited !== false && (
        <HistoryFor def={def} id={showId?.toString()} />
      )}
    </>
  );
};

/** The history of the record, with the labels and formats of the fields of the definition. */
export const HistoryFor = ({ def, id }: { def: ResourceDef; id: string | undefined }) => {
  const labelOf = useFieldLabel(`${def.key}.fields`);
  const fields = def.fields.filter(
    (field) => field.type !== "array" && field.type !== "signature" && (!def.historyFields || def.historyFields.includes(field.name)),
  );
  const labels = Object.fromEntries(fields.map((field) => [field.name, labelOf(field)]));
  const formats = Object.fromEntries(
    fields
      .filter((field) => ["money", "quantity", "decimal", "percent", "boolean", "date", "datetime", "cnpj", "phone", "cep"].includes(field.type))
      .map((field) => [field.name, (value: unknown) => String(displayValue(field, value))]),
  );
  return <HistoryPanel resource={def.name} permission={def.permission} id={id} fields={labels} formats={formats} />;
};
