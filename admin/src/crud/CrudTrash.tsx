import { TrashList } from "../components/TrashList";
import { displayValue } from "./display";
import { useFieldLabel } from "./FormFields";
import type { ResourceDef } from "./types";

/** The trash of a resource: the columns of its list that are fields of the record. */
export const CrudTrash = ({ def }: { def: ResourceDef }) => {
  const labelOf = useFieldLabel(`${def.key}.fields`);
  const fields = def.columns
    .map((column) => def.fields.find((field) => field.name === column.field))
    .filter((field) => field && !["ref", "enum", "user", "array", "tags"].includes(field.type))
    .slice(0, 4)
    .map((field) => field!);
  return (
    <TrashList
      resource={def.name}
      permission={def.permission}
      title={`${def.key}.trash`}
      fields={Object.fromEntries(fields.map((field) => [field.name, labelOf(field)]))}
      formats={Object.fromEntries(fields.map((field) => [field.name, (value: unknown) => String(displayValue(field, value))]))}
    />
  );
};
