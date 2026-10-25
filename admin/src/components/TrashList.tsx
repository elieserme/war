import { useState } from "react";
import { type HttpError, useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import { Box, Button } from "@mui/material";
import { DataGrid, type GridColDef } from "@mui/x-data-grid";
import { List } from "@refinedev/mui";
import { RestoreFromTrashOutlined } from "@mui/icons-material";
import { useDataGrid } from "@refinedev/mui";

import { request } from "../dataProvider";
import { type Revision, formatTimestamp, formatValue, useCan, useUserName, permissionCode } from "../history";

type TrashListProps = {
  resource: string;
  permission: string;
  /** Translation key of the page title. */
  title: string;
  /** Translation keys of the labels of the fields of the deleted record shown as columns. */
  fields: Record<string, string>;
  /** How a field is shown, when not as plain text (e.g. the CNPJ with its mask). */
  formats?: Record<string, (value: unknown) => string>;
};

type Deleted = Revision<Record<string, unknown> & { id: string }>;

/** Records deleted and not restored since, newest first (GET /{resource}/trash). */
export const TrashList = ({ resource, permission, title, fields, formats = {} }: TrashListProps) => {
  const { t } = useTranslation();
  const canRestore = useCan(permissionCode(permission, "trash"));
  const userName = useUserName();
  const invalidate = useInvalidate();
  const { open } = useNotification();
  const [restoring, setRestoring] = useState<string | null>(null);

  // The trash has no sorting or filters, only pages
  const { dataGridProps, tableQuery } = useDataGrid<Deleted, HttpError>({
    resource: `${resource}/trash`,
    sorters: { mode: "off" },
    filters: { mode: "off" },
    syncWithLocation: false,
    queryOptions: { enabled: canRestore },
  });

  const restore = async (row: Deleted) => {
    setRestoring(row.data.id);
    try {
      await request(`/${resource}/${encodeURIComponent(row.data.id)}/restore`, { method: "POST" });
      open?.({ type: "success", message: t("trash.restored") });
      await invalidate({ resource, invalidates: ["list", "many", "detail"] });
      await tableQuery.refetch();
    } catch (error) {
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setRestoring(null);
    }
  };

  const columns: GridColDef<Deleted>[] = [
    ...Object.entries(fields).map(
      ([field, label]): GridColDef<Deleted> => ({
        field,
        headerName: t(label),
        flex: 1,
        minWidth: 160,
        sortable: false,
        filterable: false,
        valueGetter: (_value, row) => (formats[field] ?? formatValue)(row.data[field]),
      }),
    ),
    {
      field: "timestamp",
      headerName: t("trash.deletedAt"),
      width: 190,
      sortable: false,
      filterable: false,
      valueGetter: (_value, row) => formatTimestamp(row.timestamp),
    },
    {
      field: "userId",
      headerName: t("trash.deletedBy"),
      width: 180,
      sortable: false,
      filterable: false,
      valueGetter: (_value, row) => userName(row.userId),
    },
    {
      field: "actions",
      headerName: "",
      align: "right",
      width: 130,
      sortable: false,
      filterable: false,
      renderCell: (params) => (
        <Box sx={{ display: "flex", alignItems: "center", height: "100%" }}>
          <Button
            size="small"
            startIcon={<RestoreFromTrashOutlined />}
            disabled={restoring !== null}
            onClick={() => void restore(params.row)}
          >
            {t("trash.restore")}
          </Button>
        </Box>
      ),
    },
  ];

  return (
    <List resource={resource} title={t(title)} canCreate={false}>
      <DataGrid
        {...dataGridProps}
        getRowId={(row) => row.data.id}
        columns={columns}
        autoHeight
        disableRowSelectionOnClick
        disableColumnMenu
        localeText={{ noRowsLabel: canRestore ? t("trash.empty") : t("trash.forbidden") }}
        sx={{ border: 0 }}
      />
    </List>
  );
};
