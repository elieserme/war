import { TrashList } from "../../components/TrashList";
import { COLOR_FIELDS } from "./fields";

export const ColorTrash = () => (
  <TrashList resource="color" permission="colors" title="Colors" fields={COLOR_FIELDS} />
);
