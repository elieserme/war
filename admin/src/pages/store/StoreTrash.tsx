import { TrashList } from "../../components/TrashList";
import { STORE_FIELDS } from "./fields";

export const StoreTrash = () => (
  <TrashList resource="stores" permission="stores" title="Stores" fields={STORE_FIELDS} />
);
