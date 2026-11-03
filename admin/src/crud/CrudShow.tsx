import { type ReactNode, useState } from "react";
import { useShow } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import {
  Box,
  Card,
  CardContent,
  Grid,
  Stack,
  Tab,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  Tabs,
  Typography,
} from "@mui/material";
import { DeleteButton, EditButton, Show } from "@refinedev/mui";

import { HistoryPanel } from "../components/HistoryPanel";
import { permissionCode, useCan } from "../history";
import { ActionBar } from "./ActionBar";
import { displayValue } from "./display";
import { useFieldLabel } from "./FormFields";
import type { FieldDef, ResourceDef, Values } from "./types";

const NUMERIC = ["money", "quantity", "decimal", "integer", "percent"];

/** A labelled value of the detail. */
export const Detail = ({
  label,
  children,
}: {
  label: string;
  children: ReactNode;
}) => (
  <Box>
    <Typography variant="caption" color="text.secondary">
      {label}
    </Typography>
    <Typography
      component="div"
      variant="body1"
      sx={{ whiteSpace: "pre-wrap", wordBreak: "break-word" }}
    >
      {children}
    </Typography>
  </Box>
);

/** The items of a nested collection as a table. */
export const ItemsTable = ({
  field,
  items,
  scope,
}: {
  field: FieldDef;
  items: Values[];
  scope: string;
}) => {
  const { t } = useTranslation();
  const labelOf = useFieldLabel(scope);
  const columns = (field.fields ?? []).filter(
    (column) => !column.hideInShow && column.type !== "signature",
  );
  return (
    <Box sx={{ overflowX: "auto" }}>
      <Table size="small">
        <TableHead>
          <TableRow>
            {columns.map((column) => (
              <TableCell
                key={column.name}
                align={NUMERIC.includes(column.type) ? "right" : "left"}
              >
                {labelOf(column)}
              </TableCell>
            ))}
          </TableRow>
        </TableHead>
        <TableBody>
          {items.map((item, index) => (
            <TableRow key={String(item.id ?? index)}>
              {columns.map((column) => (
                <TableCell
                  key={column.name}
                  align={NUMERIC.includes(column.type) ? "right" : "left"}
                >
                  {column.format
                    ? column.format(item[column.name], item)
                    : displayValue(column, item[column.name])}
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

const allows = (
  rule: boolean | ((record: Values) => boolean) | undefined,
  record: Values,
) => (typeof rule === "function" ? rule(record) : rule !== false);

/** The detail of a record: its fields, nested collections, actions, extra cards and history. */
export const CrudShow = ({ def }: { def: ResourceDef }) => {
  const { t } = useTranslation();
  const labelOf = useFieldLabel(`${def.key}.fields`);
  const { query, showId } = useShow<Values>({ resource: def.name });
  const record = query.data?.data;
  const canUpdate = useCan(permissionCode(def.permission, "update"));
  const canDelete = useCan(permissionCode(def.permission, "delete"));
  const canAudit = useCan(permissionCode(def.permission, "audit"));
  const refresh = () => query.refetch();
  // The open tab is in the hash (#images), set without the router: refine puts the query
  // string in the key of the record, so a ?tab= would load the record again on every change
  const [selected, setSelected] = useState(() => window.location.hash.slice(1) || "data");
  const selectTab = (key: string) => {
    setSelected(key);
    const url = new URL(window.location.href);
    url.hash = key === "data" ? "" : key;
    window.history.replaceState(window.history.state, "", url);
  };

  // With tabs, only the open one is mounted: its data loads when it is opened
  const history = def.audited !== false && canAudit;
  const tabs =
    def.tabs && record
      ? def.tabs.filter((tab) => !tab.visible || tab.visible(record))
      : [];
  const tabbed = !!def.tabs;
  const keys = [
    "data",
    ...tabs.map((tab) => tab.key),
    ...(history ? ["history"] : []),
  ];
  const tab = tabbed && keys.includes(selected) ? selected : "data";
  const openTab = tabs.find((item) => item.key === tab);

  const shown = def.fields.filter(
    (field) =>
      !field.hideInShow &&
      field.type !== "signature" &&
      (!field.visible || (record && field.visible(record))),
  );
  const plain = shown.filter(
    (field) => field.type !== "array" && field.type !== "textarea",
  );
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
            {record &&
              canUpdate &&
              def.canEdit !== false &&
              allows(def.canEdit, record) && (
                <EditButton resource={def.name} recordItemId={showId} />
              )}
            {record &&
              canDelete &&
              def.canDelete !== false &&
              allows(def.canDelete, record) && (
                <DeleteButton resource={def.name} recordItemId={showId} />
              )}
          </Box>
        )}
      >
        {record && tabbed && (
          <Tabs
            value={tab}
            onChange={(_, key: string) => selectTab(key)}
            sx={{
              mb: tab === "data" ? 3 : 0,
              borderBottom: 1,
              borderColor: "divider",
            }}
          >
            <Tab value="data" label={t("common.dataTab")} />
            {tabs.map((item) => (
              <Tab key={item.key} value={item.key} label={t(item.label)} />
            ))}
            {history && <Tab value="history" label={t("history.title")} />}
          </Tabs>
        )}
        {record && tab === "data" && (
          <Stack spacing={3}>
            <ActionBar def={def} record={record} refresh={refresh} />
            <Grid container spacing={2}>
              {plain.map((field) => (
                <Grid item key={field.name} xs={12} sm={6} md={4}>
                  <Detail label={labelOf(field)}>
                    {field.format
                      ? field.format(record[field.name], record)
                      : displayValue(field, record[field.name])}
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
        tab === "data" &&
        arrays.map((field) => (
          <Card key={field.name} sx={{ mt: 2 }}>
            <CardContent sx={{ p: 3 }}>
              <Typography variant="h6" sx={{ mb: 2 }}>
                {labelOf(field)}
              </Typography>
              {field.format ? (
                field.format(record[field.name], record)
              ) : (
                <ItemsTable
                  field={field}
                  items={(record[field.name] as Values[]) ?? []}
                  scope={`${def.key}.${field.name}`}
                />
              )}
            </CardContent>
          </Card>
        ))}
      {record && tab === "data" && def.showExtra?.(record, refresh)}
      {record && openTab?.render(record, refresh)}
      {def.audited !== false && (!tabbed || tab === "history") && (
        <HistoryFor def={def} id={showId?.toString()} />
      )}
    </>
  );
};

/** The history of the record, with the labels and formats of the fields of the definition. */
export const HistoryFor = ({
  def,
  id,
}: {
  def: ResourceDef;
  id: string | undefined;
}) => {
  const labelOf = useFieldLabel(`${def.key}.fields`);
  const fields = def.fields.filter(
    (field) =>
      field.type !== "array" &&
      field.type !== "signature" &&
      (!def.historyFields || def.historyFields.includes(field.name)),
  );
  const labels = Object.fromEntries(
    fields.map((field) => [field.name, labelOf(field)]),
  );
  const formats = Object.fromEntries(
    fields
      .filter((field) =>
        [
          "money",
          "quantity",
          "decimal",
          "percent",
          "boolean",
          "date",
          "datetime",
          "cnpj",
          "phone",
          "cep",
        ].includes(field.type),
      )
      .map((field) => [
        field.name,
        (value: unknown) => String(displayValue(field, value)),
      ]),
  );
  return (
    <HistoryPanel
      resource={def.name}
      permission={def.permission}
      id={id}
      fields={labels}
      formats={formats}
    />
  );
};
