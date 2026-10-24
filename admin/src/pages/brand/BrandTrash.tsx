import { TrashList } from "../../components/TrashList";
import { BRAND_FIELDS } from "./fields";

export const BrandTrash = () => (
  <TrashList resource="brand" permission="brands" title="Brands" fields={BRAND_FIELDS} />
);
