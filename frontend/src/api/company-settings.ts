/**
 * The settings of the company (GET/PUT /companies/current/settings, 02 §11): the discount
 * limit without approval, the validity of a quote, the default warranty of a service order,
 * negative stock and the cash session. Every active member reads them; settings.update changes them.
 */
import { useQuery } from '@tanstack/react-query';
import { api } from '@/api/client';
import type { Schema } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { STALE } from '@/providers/query-provider';

export type CompanySettings = Schema<'CompanySettings'>;

/** The values of a company that never changed them (and while they load). */
export const DEFAULT_COMPANY_SETTINGS: CompanySettings = {
  maxDiscountPercentWithoutApproval: '10.00',
  quoteValidityDays: 15,
  defaultWarrantyDays: 90,
  allowNegativeStock: false,
  requireCashSession: true,
};

export const companySettingsKey = (companyId: string | undefined) => ['company-settings', companyId];

export function useCompanySettings() {
  const { company } = useAuth();
  return useQuery({
    queryKey: companySettingsKey(company?.id),
    queryFn: ({ signal }) => api.get<CompanySettings>('/companies/current/settings', undefined, { signal }),
    enabled: !!company,
    staleTime: STALE.register,
  });
}

/** The settings once known: the saved ones, or the defaults when they cannot be read. */
export function useLoadedCompanySettings(): CompanySettings | null {
  const query = useCompanySettings();
  if (query.data) return query.data;
  return query.isError ? DEFAULT_COMPANY_SETTINGS : null;
}

/** The discount (percent) above which a sale needs sales.discount_override. */
export function useMaxDiscountWithoutApproval(): number {
  const { data } = useCompanySettings();
  return Number((data ?? DEFAULT_COMPANY_SETTINGS).maxDiscountPercentWithoutApproval);
}
