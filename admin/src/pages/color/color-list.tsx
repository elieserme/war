import { DataTable, List, EditButton } from 'react-admin';

export const ColorList = () => (
    <List>
        <DataTable>
            <DataTable.Col source="name" label="Nome" />
            <DataTable.Col source="rgb" label="RGB" />
            <DataTable.Col source="id" label="ID" />
            <EditButton />
        </DataTable>
    </List>
);