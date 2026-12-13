/**
 * Configurações > Empresa > Regras: the settings of the company (GET/PUT
 * /companies/current/settings, 02 §11): the discount a seller gives without a manager, the
 * validity of a quote, the default warranty of a service order, negative stock and the cash
 * session for cash payments. Every member reads them;
 * changing them asks settings.update.
 */
import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useForm } from 'react-hook-form';
import { toast } from 'sonner';
import { z } from 'zod';
import { api, errorMessage } from '@/api/client';
import { type CompanySettings, companySettingsKey, useCompanySettings } from '@/api/company-settings';
import { useAuth } from '@/auth/auth-context';
import { LoaderCircle } from '@/components/icons';
import { applyApiErrors } from '@/lib/forms';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Form } from '@/components/ui/form';
import { Skeleton } from '@/components/ui/skeleton';
import { FormSection, SwitchField, TextField } from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';

const whole = (min: number, max: number, message: string) =>
  z.string().trim().regex(/^\d+$/, message).refine((text) => Number(text) >= min && Number(text) <= max, message);

const schema = z.object({
  maxDiscountPercentWithoutApproval: z
    .string()
    .trim()
    .regex(/^\d{1,3}([.,]\d{1,2})?$/, 'Informe um percentual de 0 a 100, com até 2 casas.')
    .refine((text) => Number(text.replace(',', '.')) <= 100, 'Informe um percentual de 0 a 100, com até 2 casas.'),
  quoteValidityDays: whole(1, 365, 'Informe de 1 a 365 dias.'),
  defaultWarrantyDays: whole(0, 3650, 'Informe de 0 a 3650 dias.'),
  allowNegativeStock: z.boolean(),
  requireCashSession: z.boolean(),
});

type Values = z.infer<typeof schema>;

/** The form values: the percent as typed in pt-BR, without trailing zeros. */
export function rulesValues(settings: CompanySettings): Values {
  return {
    maxDiscountPercentWithoutApproval: String(Number(settings.maxDiscountPercentWithoutApproval)).replace('.', ','),
    quoteValidityDays: String(settings.quoteValidityDays),
    defaultWarrantyDays: String(settings.defaultWarrantyDays),
    allowNegativeStock: settings.allowNegativeStock,
    requireCashSession: settings.requireCashSession,
  };
}

/** The body of the PUT: the percent as a decimal string, the days as numbers. */
export function rulesBody(values: Values) {
  return {
    maxDiscountPercentWithoutApproval: values.maxDiscountPercentWithoutApproval.trim().replace(',', '.'),
    quoteValidityDays: Number(values.quoteValidityDays),
    defaultWarrantyDays: Number(values.defaultWarrantyDays),
    allowNegativeStock: values.allowNegativeStock,
    requireCashSession: values.requireCashSession,
  };
}

function RulesForm({ settings }: { settings: CompanySettings }) {
  const { can, company } = useAuth();
  const queryClient = useQueryClient();
  const editable = can('settings.update');
  const [error, setError] = useState<string | null>(null);
  const form = useForm<Values>({ resolver: zodResolver(schema), defaultValues: rulesValues(settings) });
  const save = useMutation({
    mutationFn: (values: Values) => api.put<CompanySettings>('/companies/current/settings', rulesBody(values)),
    onSuccess: (saved) => {
      queryClient.setQueryData(companySettingsKey(company?.id), saved);
      form.reset(rulesValues(saved));
      toast.success('Regras da empresa salvas.');
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  const control = form.control;
  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit((values) => (setError(null), save.mutate(values)))} noValidate>
        <Card className="mt-6">
          <CardContent className="p-5 lg:p-7.5">
            <FormAlert message={error} onClose={() => setError(null)} />
            <FormSection
              title="Regras"
              description="Valem para todos os usuários, no web, no app e no desktop."
              action={
                editable && (
                  <Button type="submit" className="mt-3" disabled={save.isPending || !form.formState.isDirty}>
                    {save.isPending && <LoaderCircle className="animate-spin" />} Salvar regras
                  </Button>
                )
              }
            >
              <TextField
                control={control}
                name="maxDiscountPercentWithoutApproval"
                label="Desconto sem aprovação (%)"
                description="Acima disso, a venda precisa de quem pode aprovar descontos."
                inputMode="decimal"
                disabled={!editable}
              />
              <TextField
                control={control}
                name="quoteValidityDays"
                label="Validade do orçamento (dias)"
                inputMode="numeric"
                disabled={!editable}
              />
              <TextField
                control={control}
                name="defaultWarrantyDays"
                label="Garantia padrão da OS (dias)"
                description="Sugerida ao abrir uma OS; cada OS pode ter a sua."
                inputMode="numeric"
                disabled={!editable}
              />
              <SwitchField
                control={control}
                name="allowNegativeStock"
                label="Permitir estoque negativo"
                description="Vende e transfere mesmo sem saldo disponível; o saldo fica negativo até a próxima entrada."
                disabled={!editable}
              />
              <SwitchField
                control={control}
                name="requireCashSession"
                label="Exigir caixa aberto para receber em dinheiro"
                description="Desligado, uma venda sem caixa aberto lança o dinheiro na conta da forma de pagamento."
                disabled={!editable}
              />
            </FormSection>
          </CardContent>
        </Card>
      </form>
    </Form>
  );
}

export function CompanyRules() {
  const query = useCompanySettings();
  if (query.isError) return <FormAlert message={errorMessage(query.error)} />;
  if (!query.data) return <Skeleton className="mt-6 h-48 w-full" />;
  return <RulesForm settings={query.data} />;
}
