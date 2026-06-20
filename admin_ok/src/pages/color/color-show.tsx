import { Show, SimpleShowLayout, TextField } from 'react-admin';

export const ColorShow = () => (
    <Show>
        <SimpleShowLayout>
            <TextField source="id" />
            <TextField source="name" />
            <TextField source="rgb" />
        </SimpleShowLayout>
    </Show>
);