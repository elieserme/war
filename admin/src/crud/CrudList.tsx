import { useState } from "react";
import type { CrudFilter, HttpError } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router-dom";

import { Box, Button, MenuItem, Stack, TextField } from "@mui/material";
import { DataGrid, type GridColDef, type GridRowSelectionModel } from "@mui/x-data-grid";
import { CreateButton, DeleteButton, EditButton, List, ShowButton, useDataGrid } from "@refinedev/mui";
import { FilterAltOffOutlined, SearchOutlined } from "@mui/icons-material";

import { RefSelect } from "../components/inputs/RefSelect";
import { EnumSelect, UserSelect } from "../components/inputs/Selects";
import { TrashButton } from "../components/TrashButton";
import { permissionCode, useCan } from "../history";
import { displayValue } from "./display";
import { useFieldLabel } from "./FormFields";
import type { ColumnDef, FieldDef, FilterDef, ResourceDef, Values } from "./types";

export const routeOf = (def: ResourceDef) => def.route ?? `/${def.name}`;

const allows = (rule: boolean | ((record: Values) => boolean) | undefined, record: Values) =>
  typeof rule === "function" ? rule(record) : rule !== false;

/** The list of a resource: search, filters, server-side pages and sorting (05 §7). */
export const CrudList = ({ def }: { def: ResourceDef }) => {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const labelOf = useFieldLabel(`${def.key}.fields`);
  const canCreate = useCan(permissionCode(def.permission, "create")) && def.canCreate !== false;
  const canUpdate = useCan(permissionCode(def.permission, "update")) && def.canEdit !== false;
  const canDelete = useCan(permissionCode(def.permission, "delete")) && def.canDelete !== false;
  const [text, setText] = useState("");
  const [selected, setSelected] = useState<GridRowSelectionModel>([]);
  // Filters can come in the link, e.g. /stock/movements?productId=...
  const [params] = useSearchParams();
  const [filters, setFilters] = useState<Record<string, unknown>>(() =>
    Object.fromEntries((def.filters ?? []).filter((filter) => params.get(filter.name)).map((filter) => [filter.name, params.get(filter.name)])),
  );

  const toFilters = (q: string, values: Record<string, unknown>): CrudFilter[] => [
    ...(q ? [{ field: "q", operator: "eq" as const, value: q }] : []),
    ...Object.entries(values)
      .filter(([, value]) => value !== null && value !== undefined && value !== "")
      .map(([field, value]) => ({ field, operator: "eq" as const, value })),
  ];

  const { dataGridProps, setFilters: applyFilters } = useDataGrid<Values, HttpError>({
    resource: def.name,
    sorters: def.sort ? { initial: [def.sort] } : undefined,
    filters: { mode: "server", defaultBehavior: "replace", initial: toFilters("", filters) },
    syncWithLocation: false,
  });

  const update = (name: string, value: unknown) => {
    const next = { ...filters, [name]: value };
    setFilters(next);
    applyFilters(toFilters(text, next), "replace");
  };

  const fieldOf = (column: ColumnDef): FieldDef =>
    def.fields.find((field) => field.name === column.field) ?? {
      name: column.field,
      type: column.type ?? "text",
      enumName: column.enumName,
      ref: column.ref,
    };

  const columns: GridColDef<Values>[] = [
    ...def.columns.map((column): GridColDef<Values> => {
      const field = fieldOf(column);
      const numeric = ["money", "quantity", "decimal", "integer", "percent"].includes(field.type);
      return {
        field: column.field,
        headerName: column.label ? t(column.label) : labelOf(field),
        flex: column.flex ?? (column.width ? undefined : 1),
        width: column.width,
        minWidth: column.width ? undefined : 140,
        sortable: column.sortable ?? !def.listOnly,
        filterable: false,
        align: numeric ? "right" : "left",
        headerAlign: numeric ? "right" : "left",
        renderCell: (params) => (column.render ? column.render(params.row) : displayValue(field, params.row[column.field])),
      };
    }),
    {
      field: "actions",
      headerName: "",
      align: "right",
      width: def.listOnly ? 120 : def.rowActions ? 190 : 150,
      sortable: false,
      filterable: false,
      renderCell: (params) => (
        <Box sx={{ display: "flex", gap: 0.5, alignItems: "center", justifyContent: "flex-end", height: "100%" }}
          onClick={(event) => event.stopPropagation()}>
          {def.rowActions?.(params.row)}
          {!def.listOnly && canUpdate && allows(def.canEdit, params.row) && <EditButton hideText resource={def.name} recordItemId={params.id} />}
          {!def.listOnly && <ShowButton hideText resource={def.name} recordItemId={params.id} />}
          {!def.listOnly && canDelete && allows(def.canDelete, params.row) && <DeleteButton hideText resource={def.name} recordItemId={params.id} />}
        </Box>
      ),
    },
  ];

  return (
    <List
      resource={def.name}
      title={t(`${def.key}.titles.list`)}
      headerButtons={() => (
        <Box sx={{ display: "flex", gap: 1, flexWrap: "wrap", justifyContent: "flex-end" }}>
          {def.listButtons}
          <TrashButton resource={routeOf(def).slice(1)} permission={def.permission} visible={def.audited !== false} />
          {canCreate && def.canCreate !== false && <CreateButton resource={def.name} />}
        </Box>
      )}
    >
      {(def.search !== false || (def.filters?.length ?? 0) > 0) && (
        <Stack direction={{ xs: "column", md: "row" }} spacing={1} sx={{ mb: 2 }} flexWrap="wrap" useFlexGap>
          {def.search !== false && (
            <Box component="form" sx={{ display: "flex", gap: 1 }}
              onSubmit={(event) => {
                event.preventDefault();
                applyFilters(toFilters(text, filters), "replace");
              }}>
              <TextField label={t("common.search")} value={text} onChange={(event) => setText(event.target.value)} sx={{ width: 260 }} />
              <Button type="submit" variant="outlined" startIcon={<SearchOutlined />}>
                {t("common.search")}
              </Button>
            </Box>
          )}
          {def.filters?.map((filter) => (
            <FilterInput key={filter.name} def={def} filter={filter} value={filters[filter.name]} onChange={(value) => update(filter.name, value)} />
          ))}
          {Object.values(filters).some((value) => value !== null && value !== undefined && value !== "") && (
            <Button startIcon={<FilterAltOffOutlined />}
              onClick={() => {
                setFilters({});
                applyFilters(toFilters(text, {}), "replace");
              }}>
              {t("buttons.clear")}
            </Button>
          )}
        </Stack>
      )}
      {def.selection && selected.length > 0 && (
        <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 1 }}>
          {def.selection(
            dataGridProps.rows.filter((row) => selected.includes((def.rowId ?? ((each: Values) => String(each.id)))(row))),
            () => setSelected([]),
          )}
        </Stack>
      )}
      <DataGrid
        {...dataGridProps}
        checkboxSelection={!!def.selection}
        rowSelectionModel={selected}
        onRowSelectionModelChange={setSelected}
        keepNonExistentRowsSelected={false}
        columns={columns}
        autoHeight
        disableRowSelectionOnClick
        disableColumnMenu
        getRowId={def.rowId ?? ((row) => String(row.id))}
        onRowClick={def.listOnly ? undefined : (params) => navigate(`${routeOf(def)}/show/${params.id}`)}
        sx={{ border: 0, "& .MuiDataGrid-row": { cursor: def.listOnly ? "default" : "pointer" } }}
      />
    </List>
  );
};

type FilterInputProps = { def: ResourceDef; filter: FilterDef; value: unknown; onChange: (value: unknown) => void };

const FilterInput = ({ def, filter, value, onChange }: FilterInputProps) => {
  const { t } = useTranslation();
  const label = useFieldLabel(`${def.key}.fields`)(filter);
  switch (filter.type) {
    case "enum":
      return (
        <EnumSelect enumName={filter.enumName ?? filter.name} label={label} value={value as string} emptyLabel={t("inputs.all")}
          onChange={onChange} sx={{ minWidth: 180 }} />
      );
    case "ref":
      return (
        <Box sx={{ minWidth: 240 }}>
          <RefSelect resource={filter.ref ?? ""} label={label} value={value as string} optionLabel={filter.refLabel} onChange={(id) => onChange(id)} />
        </Box>
      );
    case "user":
      return (
        <Box sx={{ minWidth: 220 }}>
          <UserSelect label={label} value={value as string} onChange={onChange} />
        </Box>
      );
    case "date":
      return <TextField type="date" label={label} InputLabelProps={{ shrink: true }} value={value ?? ""} onChange={(event) => onChange(event.target.value)} />;
    case "boolean":
      return (
        <TextField select label={label} value={value === undefined || value === null ? "" : String(value)} sx={{ minWidth: 190 }}
          onChange={(event) => onChange(event.target.value === "" ? null : event.target.value)}>
          <MenuItem value="">{t("inputs.all")}</MenuItem>
          <MenuItem value="true">{t("inputs.yes")}</MenuItem>
          <MenuItem value="false">{t("inputs.no")}</MenuItem>
        </TextField>
      );
    default:
      return <TextField label={label} value={value ?? ""} onChange={(event) => onChange(event.target.value)} />;
  }
};
