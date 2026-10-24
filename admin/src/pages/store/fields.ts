import { formatCnpj } from "../../shared/documents";

/** Translation keys of the fields shown in the history and the trash. */
export const STORE_FIELDS = { name: "stores.fields.name", cnpj: "stores.fields.cnpj" };

/** How those fields are shown: the CNPJ with its mask. */
export const STORE_FORMATS = { cnpj: (value: unknown) => formatCnpj(value as string | null) };
