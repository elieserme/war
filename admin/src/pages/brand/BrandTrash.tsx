import { TrashList } from "../../components/TrashList";
import { BRAND_FIELDS } from "./fields";

export const BrandTrash = () => (
  <TrashList resource="brands" permission="brands" title="brands.trash" fields={BRAND_FIELDS} />
);
