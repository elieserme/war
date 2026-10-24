import type { HttpError } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";

import { Box, Button, Chip, Stack, TextField, Typography } from "@mui/material";
import { DataGrid, type GridColDef } from "@mui/x-data-grid";
import { CreateButton, DeleteButton, EditButton, List, ShowButton, useDataGrid } from "@refinedev/mui";
import { SearchOutlined } from "@mui/icons-material";

import { TrashButton } from "../../components/TrashButton";
import type { Brand } from "../../models";

type SearchValues = { name: string };

export const BrandList = () => {
  const { t } = useTranslation();
  const { dataGridProps, search } = useDataGrid<Brand, HttpError, SearchValues>({
    onSearch: (values) =>
      values.name ? [{ field: "name", operator: "contains", value: values.name }] : [],
  });

  const { register, handleSubmit } = useForm<SearchValues>({ defaultValues: { name: "" } });

  const columns: GridColDef[] = [
    { field: "name", headerName: t("brands.fields.name"), flex: 1, minWidth: 180 },
    {
      field: "models",
      headerName: t("brands.fields.models"),
      flex: 2,
      minWidth: 260,
      sortable: false,
      filterable: false,
      renderCell: (params) => {
        const models: { id?: string; name: string }[] = params.value ?? [];
        if (models.length === 0) {
          return (
            <Typography variant="body2" color="text.secondary" sx={{ alignSelf: "center" }}>
              {t("brands.noModels")}
            </Typography>
          );
        }
        return (
          <Stack direction="row" spacing={0.5} sx={{ alignItems: "center", height: "100%", overflow: "hidden" }}>
            {models.slice(0, 4).map((model, index) => (
              <Chip key={model.id ?? index} label={model.name} size="small" />
            ))}
            {models.length > 4 && (
              <Chip label={`+${models.length - 4}`} size="small" variant="outlined" />
            )}
          </Stack>
        );
      },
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
          <TrashButton resource="brands" permission="brands" />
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
