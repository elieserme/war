/**
 * Configurações > Empresa: the registration of the company (GET/PUT /companies/current) and
 * its logo (PUT/DELETE /companies/current/logo). The CNPJ is the company itself and is never
 * edited; the CEP fills the address. Editing asks company.update; company.read only reads.
 */
import { useEffect, useRef, useState } from 'react';
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { formatCnpj } from '@/shared/documents';
import { formatCep, formatPhone } from '@/shared/format';
import { optionsOf, TAX_REGIME } from '@/shared/labels';
import { maskCep, maskPhone } from '@/shared/masks';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Building2, ImagePlus, LoaderCircle, Trash2 } from '@/components/icons';
import { useForm, UseFormReturn } from 'react-hook-form';
import { toast } from 'sonner';
import { z } from 'zod';
import { applyApiErrors } from '@/lib/forms';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Form } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormSection, SelectField, TextField } from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';
import { CompanyRules } from './company-rules';

export interface Company {
  id: string;
  cnpj: string;
  legalName: string;
  tradeName: string;
  taxRegime: string;
  stateRegistration: string | null;
  municipalRegistration: string | null;
  cnae: string | null;
  website: string | null;
  email: string | null;
  phone: string | null;
  zipCode: string | null;
  street: string | null;
  number: string | null;
  complement: string | null;
  district: string | null;
  city: string | null;
  cityIbgeCode: string | null;
  state: string | null;
  logoUrl: string | null;
  logoThumbUrl: string | null;
}

const digits = (text: string) => text.replace(/\D/g, '');
const shown = (text: string) => (text === '—' ? '' : text);

/** The CNAE as written on the cartão CNPJ: 4751-2/01. */
export const formatCnae = (cnae: string) => (/^\d{7}$/.test(cnae) ? `${cnae.slice(0, 4)}-${cnae.slice(4, 5)}/${cnae.slice(5)}` : cnae);

/** The site with its scheme: "loja.com.br" is https://loja.com.br. */
export const withScheme = (site: string) => (site === '' || /^https?:\/\//i.test(site) ? site : `https://${site}`);

const validSite = (site: string) => {
  try {
    const url = new URL(withScheme(site));
    return /^https?:$/.test(url.protocol) && url.hostname.includes('.');
  } catch {
    return false;
  }
};

const schema = z.object({
  legalName: z.string().trim().min(1, 'Informe a razão social.').max(255),
  tradeName: z.string().trim().min(1, 'Informe o nome fantasia.').max(255),
  taxRegime: z.string().min(1),
  stateRegistration: z.string().max(255),
  municipalRegistration: z.string().max(50),
  cnae: z.string().refine((value) => value === '' || digits(value).length === 7, 'CNAE com 7 dígitos (4751-2/01).'),
  website: z.string().trim().max(255).refine((value) => value === '' || validSite(value), 'Endereço inválido (ex.: loja.com.br).'),
  email: z.union([
    z.literal(''),
    z.string().trim().email('E-mail inválido.').max(255),
  ]),
  phone: z
    .string()
    .refine(
      (value) => value === '' || [10, 11].includes(digits(value).length),
      'Telefone com DDD.',
    ),
  zipCode: z
    .string()
    .refine(
      (value) => value === '' || digits(value).length === 8,
      'CEP com 8 dígitos.',
    ),
  street: z.string().max(255),
  number: z.string().max(255),
  complement: z.string().max(255),
  district: z.string().max(255),
  city: z.string().max(255),
  cityIbgeCode: z.string().max(7),
  state: z
    .string()
    .refine(
      (value) => value === '' || /^[A-Za-z]{2}$/.test(value),
      'UF com 2 letras.',
    ),
});
type Values = z.infer<typeof schema>;

export function companyValues(company: Company): Values {
  return {
    legalName: company.legalName,
    tradeName: company.tradeName,
    taxRegime: company.taxRegime,
    stateRegistration: company.stateRegistration ?? '',
    municipalRegistration: company.municipalRegistration ?? '',
    cnae: company.cnae ? formatCnae(company.cnae) : '',
    website: company.website ?? '',
    email: company.email ?? '',
    phone: company.phone ? shown(formatPhone(company.phone)) : '',
    zipCode: company.zipCode ? shown(formatCep(company.zipCode)) : '',
    street: company.street ?? '',
    number: company.number ?? '',
    complement: company.complement ?? '',
    district: company.district ?? '',
    city: company.city ?? '',
    cityIbgeCode: company.cityIbgeCode ?? '',
    state: company.state ?? '',
  };
}

/** The body of PUT /companies/current: the masks out, empty as null. */
export function companyBody(values: Values) {
  const text = (value: string) => value.trim() || null;
  return {
    legalName: values.legalName.trim(),
    tradeName: values.tradeName.trim(),
    taxRegime: values.taxRegime,
    stateRegistration: text(values.stateRegistration),
    municipalRegistration: text(values.municipalRegistration),
    cnae: digits(values.cnae) || null,
    website: text(withScheme(values.website.trim())),
    email: text(values.email),
    phone: digits(values.phone) || null,
    zipCode: digits(values.zipCode) || null,
    street: text(values.street),
    number: text(values.number),
    complement: text(values.complement),
    district: text(values.district),
    city: text(values.city),
    cityIbgeCode: text(values.cityIbgeCode),
    state: text(values.state.toUpperCase()),
  };
}

/** The CEP fills street, district, city and UF. */
function useCepLookup(form: UseFormReturn<Values>) {
  const zipCode = digits(form.watch('zipCode'));
  const looked = useRef(zipCode);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    if (zipCode.length !== 8 || looked.current === zipCode) return;
    looked.current = zipCode;
    setBusy(true);
    api
      .get<{
        street: string;
        district: string;
        city: string;
        cityIbgeCode: string;
        state: string;
      }>(`/utils/cep/${zipCode}`, undefined, { auth: false })
      .then((found) => {
        for (const field of [
          'street',
          'district',
          'city',
          'state',
          'cityIbgeCode',
        ] as const) {
          form.setValue(field, found[field] ?? '', {
            shouldValidate: !!found[field],
            shouldDirty: true,
          });
        }
      })
      .catch(() =>
        form.setError('zipCode', {
          type: 'server',
          message: 'CEP não encontrado. Preencha o endereço.',
        }),
      )
      .finally(() => setBusy(false));
  }, [zipCode, form]);
  return busy;
}

function Logo({ company, editable }: { company: Company; editable: boolean }) {
  const queryClient = useQueryClient();
  const { reload } = useAuth();
  const confirm = useConfirm();
  const input = useRef<HTMLInputElement>(null);
  const done = async (message: string) => {
    await queryClient.invalidateQueries({ queryKey: ['company'] });
    await reload();
    toast.success(message);
  };
  const upload = useMutation({
    mutationFn: (file: File) => {
      const body = new FormData();
      body.append('file', file);
      return api.put('/companies/current/logo', body);
    },
    onSuccess: () => done('Logo atualizado.'),
    onError: (e) => toast.error(errorMessage(e)),
    onSettled: () => {
      if (input.current) input.current.value = '';
    },
  });
  const remove = () =>
    confirm({
      title: 'Remover o logo?',
      confirmLabel: 'Remover',
      destructive: true,
      action: async () => {
        await api.delete('/companies/current/logo');
        await done('Logo removido.');
      },
    });
  return (
    <div className="flex items-center gap-4 sm:col-span-2">
      <div className="relative flex size-20 shrink-0 items-center justify-center overflow-hidden rounded-xl border border-border bg-muted">
        {company.logoThumbUrl ? (
          <img
            src={company.logoThumbUrl}
            alt=""
            className="size-full object-contain"
          />
        ) : (
          <Building2 className="size-8 text-muted-foreground" />
        )}
        {upload.isPending && (
          <div className="absolute inset-0 flex items-center justify-center bg-background/70">
            <LoaderCircle className="size-5 animate-spin" />
          </div>
        )}
      </div>
      {editable && (
        <div className="flex flex-wrap gap-2">
          <input
            ref={input}
            type="file"
            accept="image/png,image/jpeg,image/webp"
            hidden
            onChange={(event) =>
              event.target.files?.[0] && upload.mutate(event.target.files[0])
            }
          />
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={upload.isPending}
            onClick={() => input.current?.click()}
          >
            <ImagePlus /> {company.logoUrl ? 'Trocar logo' : 'Enviar logo'}
          </Button>
          {company.logoUrl && (
            <Button type="button" variant="ghost" size="sm" onClick={remove}>
              <Trash2 /> Remover
            </Button>
          )}
        </div>
      )}
    </div>
  );
}

function CompanyForm({ company }: { company: Company }) {
  const { can, reload } = useAuth();
  const queryClient = useQueryClient();
  const editable = can('company.update');
  const [error, setError] = useState<string | null>(null);
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: companyValues(company),
  });
  const busy = useCepLookup(form);
  const save = useMutation({
    mutationFn: (values: Values) =>
      api.put<Company>('/companies/current', companyBody(values)),
    onSuccess: async (saved) => {
      queryClient.setQueryData(['company', company.id], saved);
      form.reset(companyValues(saved));
      await reload();
      toast.success('Dados da empresa salvos.');
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  const control = form.control;
  const disabled = !editable;
  return (
    <Form {...form}>
      <form
        onSubmit={form.handleSubmit(
          (values) => (setError(null), save.mutate(values)),
        )}
        noValidate
      >
        <PageToolbar
          description="Os dados que saem nos documentos, nos e-mails e na cobrança."
          actions={
            editable && (
              <Button
                type="submit"
                disabled={save.isPending || !form.formState.isDirty}
              >
                {save.isPending && <LoaderCircle className="animate-spin" />}{' '}
                Salvar
              </Button>
            )
          }
        />
        <FormAlert message={error} onClose={() => setError(null)} />
        <Card>
          <CardContent className="p-5 lg:p-7.5">
            <FormSection
              title="Identificação"
              description="O CNPJ é a própria empresa e não muda aqui; para trocar, fale com o suporte."
            >
              <Logo company={company} editable={editable} />
              <div className="space-y-2">
                <Label htmlFor="cnpj">CNPJ</Label>
                <Input id="cnpj" value={formatCnpj(company.cnpj)} disabled />
              </div>
              <SelectField
                control={control}
                name="taxRegime"
                label="Regime tributário"
                options={optionsOf(TAX_REGIME)}
                disabled={disabled}
              />
              <TextField
                className="sm:col-span-2"
                control={control}
                name="legalName"
                label="Razão social"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="tradeName"
                label="Nome fantasia"
                description="O nome que aparece no sistema."
                disabled={disabled}
              />
              <TextField
                control={control}
                name="stateRegistration"
                label="Inscrição estadual"
                description="Da NF-e."
                disabled={disabled}
              />
              <TextField
                control={control}
                name="municipalRegistration"
                label="Inscrição municipal"
                description="Da NFS-e."
                disabled={disabled}
              />
              <TextField
                control={control}
                name="cnae"
                label="CNAE principal"
                description="A atividade do cartão CNPJ, como 4751-2/01."
                inputMode="numeric"
                disabled={disabled}
              />
            </FormSection>
            <FormSection
              title="Contato"
              description="Para onde vão os avisos da conta e da cobrança."
            >
              <TextField
                control={control}
                name="email"
                label="E-mail"
                type="email"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="phone"
                label="Telefone"
                mask={maskPhone}
                inputMode="tel"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="website"
                label="Site"
                inputMode="url"
                placeholder="loja.com.br"
                disabled={disabled}
              />
            </FormSection>
            <FormSection title="Endereço" description="O CEP preenche o resto.">
              <TextField
                control={control}
                name="zipCode"
                label={busy ? 'CEP (buscando…)' : 'CEP'}
                mask={maskCep}
                inputMode="numeric"
                disabled={disabled}
              />
              <div className="hidden sm:block" />
              <TextField
                className="sm:col-span-2"
                control={control}
                name="street"
                label="Logradouro"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="number"
                label="Número"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="complement"
                label="Complemento"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="district"
                label="Bairro"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="city"
                label="Cidade"
                disabled={disabled}
              />
              <TextField
                control={control}
                name="state"
                label="UF"
                maxLength={2}
                disabled={disabled}
              />
            </FormSection>
          </CardContent>
        </Card>
      </form>
    </Form>
  );
}

export function CompanyPage() {
  const { company } = useAuth();
  const query = useQuery({
    queryKey: ['company', company?.id],
    queryFn: () => api.get<Company>('/companies/current'),
  });
  if (query.isError) return <FormAlert message={errorMessage(query.error)} />;
  if (!query.data) return <Skeleton className="h-96 w-full" />;
  return (
    <>
      <CompanyForm key={query.data.id} company={query.data} />
      <CompanyRules />
    </>
  );
}
