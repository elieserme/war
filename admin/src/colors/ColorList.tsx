import { DataTable } from "@/components/data-table";
import { List } from "@/components/list";

export const ColorList = () => (
    <List sort={{ field: 'name', order: 'DESC' }}>
        <DataTable>
            <DataTable.Col source="name" label="Nome" />
            <DataTable.Col source="rgb" label="RGB" />
            <DataTable.Col source="id" label="ID" />
        </DataTable>
    </List>
);