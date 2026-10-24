import type { HttpError } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";

import { Box, Button, TextField, Typography } from "@mui/material";
import { DataGrid, type GridColDef } from "@mui/x-data-grid";
import { CreateButton, DeleteButton, EditButton, List, ShowButton, useDataGrid } from "@refinedev/mui";
import { SearchOutlined } from "@mui/icons-material";

import { TrashButton } from "../../components/TrashButton";
import type { Color } from "../../models";

type SearchValues = { name: string };

export const ColorList = () => {
  const { t } = useTranslation();
  const { dataGridProps, search } = useDataGrid<Color, HttpError, SearchValues>({
    onSearch: (values) =>
      values.name ? [{ field: "name", operator: "contains", value: values.name }] : [],
  });

  const { register, handleSubmit } = useForm<SearchValues>({ defaultValues: { name: "" } });

  const columns: GridColDef[] = [
    { field: "name", headerName: t("colors.fields.name"), flex: 1, minWidth: 180 },
    {
      field: "rgb",
      headerName: t("colors.fields.rgb"),
      width: 180,
      renderCell: (params) => (
        <Box sx={{ display: "flex", alignItems: "center", gap: 1, height: "100%" }}>
          <Box
            sx={{
              width: 20,
              height: 20,
              borderRadius: 0.75,
              border: "1px solid",
              borderColor: "divider",
              bgcolor: params.value || "transparent",
            }}
          />
          <Typography variant="body2">{params.value}</Typography>
        </Box>
      ),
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
          <TextField
            label={t("common.searchByName")}
            size="small"
            {...register("name")}
            sx={{ width: 240 }}
          />
          <Button type="submit" variant="outlined" startIcon={<SearchOutlined />}>
            {t("common.search")}
          </Button>
          <TrashButton resource="colors" permission="colors" />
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
