import { TrashList } from "../../components/TrashList";
import { COLOR_FIELDS } from "./fields";

export const ColorTrash = () => (
  <TrashList resource="colors" permission="colors" title="colors.trash" fields={COLOR_FIELDS} />
);
