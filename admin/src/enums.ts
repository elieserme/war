import { useCustom } from "@refinedev/core";

/** One value of an enum with its pt-BR label (GET /enums, 04 §13). */
export interface EnumOption {
  value: string;
  label: string;
}

export type Enums = Record<string, EnumOption[]>;

/** Values the API takes that are not in GET /enums. */
const LOCAL_ENUMS: Enums = {
  direction: [
    { value: "credit", label: "Entrada" },
    { value: "debit", label: "Saída" },
  ],
  stockDirection: [
    { value: "in", label: "Entrada" },
    { value: "out", label: "Saída" },
  ],
  approvalStatus: [
    { value: "pending", label: "Pendente" },
    { value: "approved", label: "Aprovado" },
    { value: "rejected", label: "Recusado" },
  ],
  bulkPriceMode: [
    { value: "percent", label: "Percentual a aplicar (%)" },
    { value: "fixed", label: "Valor a somar (R$)" },
  ],
  signatureKind: [
    { value: "customer", label: "Cliente" },
    { value: "technician", label: "Técnico" },
  ],
  sourceType: [
    { value: "manual", label: "Manual" },
    { value: "sales_order", label: "Venda" },
    { value: "service_order", label: "Ordem de serviço" },
    { value: "purchase_receipt", label: "Recebimento de compra" },
  ],
};

/** Every enum of the API, read once per session: they only change with the API. */
export function useEnums(): Enums {
  const { data } = useCustom<Enums>({
    url: "/enums",
    method: "get",
    queryOptions: { staleTime: Infinity, cacheTime: Infinity },
    errorNotification: false,
  });
  return { ...LOCAL_ENUMS, ...data?.data };
}

/** The label of a value of an enum, or the value itself while the enums load. */
export function useEnumLabel(): (name: string, value: unknown) => string {
  const enums = useEnums();
  return (name, value) => {
    if (value === null || value === undefined || value === "") return "—";
    return enums[name]?.find((option) => option.value === String(value))?.label ?? String(value);
  };
}

/** Chip colors of the statuses of the documents. */
export const STATUS_COLORS: Record<string, "default" | "primary" | "success" | "warning" | "error" | "info"> = {
  draft: "default",
  open: "info",
  quote: "info",
  sent: "info",
  counting: "warning",
  diagnosing: "warning",
  awaiting_approval: "warning",
  awaiting_parts: "warning",
  partially_received: "warning",
  partial: "warning",
  approved: "primary",
  in_progress: "primary",
  confirmed: "primary",
  completed: "success",
  delivered: "success",
  received: "success",
  closed: "success",
  paid: "success",
  active: "success",
  cancelled: "error",
  expired: "error",
  suspended: "error",
};
