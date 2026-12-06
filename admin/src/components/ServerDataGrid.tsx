import { Card } from "@mui/material";
import { DataGrid, type DataGridProps, type GridColDef, type GridPaginationModel, type GridValidRowModel } from "@mui/x-data-grid";

interface ServerDataGridProps<R extends GridValidRowModel>
  extends Omit<
    DataGridProps<R>,
    "rows" | "columns" | "rowCount" | "paginationMode" | "paginationModel" | "onPaginationModelChange"
  > {
  rows: R[];
  columns: GridColDef<R>[];
  total: number;
  loading: boolean;
  paging: GridPaginationModel;
  onPagingChange: (model: GridPaginationModel) => void;
  onRowSelect?: (row: R) => void;
}

/** Reusable server-paginated MUI DataGrid wrapped in a Card with consistent admin defaults. */
export function ServerDataGrid<R extends GridValidRowModel>({
  rows,
  columns,
  total,
  loading,
  paging,
  onPagingChange,
  onRowSelect,
  pageSizeOptions = [25, 50, 100],
  sx,
  ...rest
}: ServerDataGridProps<R>) {
  return (
    <Card>
      <DataGrid
        autoHeight
        rows={rows}
        columns={columns}
        rowCount={total}
        loading={loading}
        paginationMode="server"
        paginationModel={paging}
        onPaginationModelChange={onPagingChange}
        pageSizeOptions={pageSizeOptions}
        disableColumnMenu
        disableRowSelectionOnClick
        onRowClick={onRowSelect ? ({ row }) => onRowSelect(row) : undefined}
        sx={[
          { border: 0 },
          ...(onRowSelect ? [{ "& .MuiDataGrid-row": { cursor: "pointer" } }] : []),
          ...(Array.isArray(sx) ? sx : sx ? [sx] : []),
        ]}
        {...rest}
      />
    </Card>
  );
}
