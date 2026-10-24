import { TrashList } from "../../components/TrashList";
import { STORE_FIELDS, STORE_FORMATS } from "./fields";

export const StoreTrash = () => (
  <TrashList resource="stores" permission="stores" title="stores.trash" fields={STORE_FIELDS} formats={STORE_FORMATS} />
);
