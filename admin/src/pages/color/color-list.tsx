import { DataTable, List } from 'react-admin';

export const ColorList = () => (
    <List>
        <DataTable>
            <DataTable.Col source="name" />
            <DataTable.Col source="rgb" />
        </DataTable>
    </List>
);