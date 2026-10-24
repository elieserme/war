import type { HttpError } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";

import { Box, Button, TextField } from "@mui/material";
import { DataGrid, type GridColDef } from "@mui/x-data-grid";
import { CreateButton, DeleteButton, EditButton, List, ShowButton, useDataGrid } from "@refinedev/mui";
import { SearchOutlined } from "@mui/icons-material";

import { TrashButton } from "../../components/TrashButton";
import type { Store } from "../../models";
import { formatCnpj } from "../../shared/documents";

type SearchValues = { name: string };

export const StoreList = () => {
  const { t } = useTranslation();
  const { dataGridProps, search } = useDataGrid<Store, HttpError, SearchValues>({
    onSearch: (values) =>
      values.name ? [{ field: "name", operator: "contains", value: values.name }] : [],
  });

  const { register, handleSubmit } = useForm<SearchValues>({ defaultValues: { name: "" } });

  const columns: GridColDef[] = [
    { field: "name", headerName: t("stores.fields.name"), flex: 1, minWidth: 180 },
    {
      field: "cnpj",
      headerName: t("stores.fields.cnpj"),
      width: 200,
      valueFormatter: (value: string | null) => formatCnpj(value),
    },
    {
      field: "actions",
      headerName: "",
      headerAlign: "right",
      align: "right",
      width: 150,
      sortable: false,
      filterable: false,
      renderCell: (params) => (
        <Box sx={{ display: "flex", gap: 0.5, alignItems: "center", height: "100%" }}>
          <EditButton hideText recordItemId={params.id} />
          <ShowButton hideText recordItemId={params.id} />
          <DeleteButton hideText recordItemId={params.id} />
        </Box>
      ),
    },
  ];

  return (
    <List
      headerButtons={({ createButtonProps }) => (
        <Box component="form" onSubmit={handleSubmit((values) => search(values))} sx={{ display: "flex", gap: 1 }}>
          <TextField label={t("common.searchByName")} size="small" {...register("name")} sx={{ width: 240 }} />
          <Button type="submit" variant="outlined" startIcon={<SearchOutlined />}>
            {t("common.search")}
          </Button>
          <TrashButton resource="stores" permission="stores" />
          <CreateButton {...createButtonProps} />
        </Box>
      )}
    >
      <DataGrid
        {...dataGridProps}
        columns={columns}
        autoHeight
        disableRowSelectionOnClick
        sx={{ border: 0 }}
      />
    </List>
  );
};