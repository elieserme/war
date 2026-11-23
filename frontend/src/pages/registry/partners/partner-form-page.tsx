/**
 * Novo / editar cliente ou fornecedor (/registry/partners/new, /registry/partners/:id/edit):
 * identification (the CNPJ fills the name and address), contact, commercial terms, the
 * addresses (the CEP fills the street) and the contacts.
 */
import { useEffect, useRef, useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle, Plus, Star, Trash2 } from '@/components/icons';
import { useFieldArray, useForm, UseFormReturn } from 'react-hook-form';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { toast } from 'sonner';
import { api, ApiError } from '@/api/client';
import type { CnpjLookup } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { applyApiErrors } from '@/lib/forms';
import { STATES } from '@/shared/brazil';
import { isValidCnpj, normalizeCnpj } from '@/shared/documents';
import { maskCep, maskCnpj, maskCpf, maskPhone } from '@/shared/masks';
import { digits } from '@/shared/schemas';
import { STALE } from '@/providers/query-provider';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Form } from '@/components/ui/form';
import { Skeleton } from '@/components/ui/skeleton';
import { CheckboxField, DecimalField, FormSection, SelectField, SwitchField, TextareaField, TextField } from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { useUnsavedChanges } from '@/hooks/use-unsaved-changes';
import {
  ADDRESS_KINDS,
  emptyAddress,
  emptyContact,
  IE_INDICATORS,
  Partner,
  partnerSchema,
  partnerToValues,
  PartnerValues,
  PERSON_TYPES,
  valuesToBody,
} from './partner-model';

const STATE_OPTIONS = STATES.map((state) => ({ value: state, label: state }));

interface PaymentTerm {
  id: string;
  name: string;
  active: boolean;
}

/** The CEP of an address fills its street, district, city and UF. */
function useCepLookup(form: UseFormReturn<PartnerValues>, index: number) {
  const zipCode = digits(form.watch(`addresses.${index}.zipCode`) ?? '');
  const looked = useRef(zipCode);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    if (zipCode.length !== 8 || looked.current === zipCode) return;
    looked.current = zipCode;
    setBusy(true);
    api
      .get<{ street: string; district: string; city: string; cityIbgeCode: string; state: string }>(`/utils/cep/${zipCode}`, undefined, { auth: false })
      .then((found) => {
        const set = (field: 'street' | 'district' | 'city' | 'state' | 'cityIbgeCode', value: string | undefined) =>
          form.setValue(`addresses.${index}.${field}`, value ?? '', { shouldValidate: !!value, shouldDirty: true });
        set('street', found.street);
        set('district', found.district);
        set('city', found.city);
        set('state', found.state);
        set('cityIbgeCode', found.cityIbgeCode);
      })
      .catch(() => form.setError(`addresses.${index}.zipCode`, { type: 'server', message: 'CEP não encontrado. Preencha o endereço.' }))
      .finally(() => setBusy(false));
  }, [zipCode, form, index]);
  return busy;
}

function AddressFields({ form, index, onRemove, onDefault }: { form: UseFormReturn<PartnerValues>; index: number; onRemove: () => void; onDefault: () => void }) {
  const busy = useCepLookup(form, index);
  const isDefault = form.watch(`addresses.${index}.isDefault`);
  const control = form.control;
  return (
    <div className="space-y-4 rounded-lg border border-border p-4 sm:col-span-2">
      <div className="flex items-center justify-between gap-2">
        <span className="text-sm font-medium text-foreground">Endereço {index + 1}</span>
        <div className="flex gap-1">
          <Button type="button" variant={isDefault ? 'secondary' : 'ghost'} size="sm" onClick={onDefault} aria-pressed={isDefault}>
            <Star weight={isDefault ? 'fill' : undefined} className={isDefault ? 'text-amber-400' : ''} /> {isDefault ? 'Padrão' : 'Tornar padrão'}
          </Button>
          <Button type="button" variant="ghost" size="icon-sm" onClick={onRemove} aria-label={`Remover o endereço ${index + 1}`}>
            <Trash2 />
          </Button>
        </div>
      </div>
      <div className="grid gap-4 sm:grid-cols-6">
        <SelectField control={control} name={`addresses.${index}.kind`} label="Tipo" options={ADDRESS_KINDS} className="sm:col-span-2" />
        <TextField
          control={control}
          name={`addresses.${index}.zipCode`}
          label="CEP"
          mask={maskCep}
          inputMode="numeric"
          className="sm:col-span-2"
          description={busy ? 'Buscando o endereço…' : undefined}
        />
        <div className="hidden sm:col-span-2 sm:block" />
        <TextField control={control} name={`addresses.${index}.street`} label="Logradouro" className="sm:col-span-4" />
        <TextField control={control} name={`addresses.${index}.number`} label="Número" className="sm:col-span-2" />
        <TextField control={control} name={`addresses.${index}.complement`} label="Complemento" className="sm:col-span-3" />
        <TextField control={control} name={`addresses.${index}.district`} label="Bairro" className="sm:col-span-3" />
        <TextField control={control} name={`addresses.${index}.city`} label="Cidade" className="sm:col-span-4" />
        <SelectField control={control} name={`addresses.${index}.state`} label="UF" options={STATE_OPTIONS} placeholder="UF" className="sm:col-span-2" />
      </div>
    </div>
  );
}

function PartnerForm({ partner }: { partner: Partner | null }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { company } = useAuth();
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [duplicate, setDuplicate] = useState<Partner | null>(null);

  const form = useForm<PartnerValues>({
    resolver: zodResolver(partnerSchema),
    mode: 'onTouched',
    defaultValues: partnerToValues(partner),
  });
  const { allowLeave } = useUnsavedChanges(form.formState.isDirty);
  const addresses = useFieldArray({ control: form.control, name: 'addresses' });
  const contacts = useFieldArray({ control: form.control, name: 'contacts' });
  const personType = form.watch('personType');

  const terms = useQuery({
    queryKey: ['payment-terms', company?.id, 'options'],
    queryFn: ({ signal }) => api.page<PaymentTerm>('/payment-terms', { page: 0, size: 100, sort: 'name' }, signal),
    staleTime: STALE.register,
  });

  // A valid CNPJ: the partner already registered, or the data of BrasilAPI for a new one
  const document = form.watch('document');
  const looked = useRef(partner?.document ?? '');
  useEffect(() => {
    const value = personType === 'individual' ? digits(document) : normalizeCnpj(document);
    const valid = personType === 'individual' ? value.length === 11 : isValidCnpj(value);
    if (!valid || looked.current === value) return;
    looked.current = value;
    setDuplicate(null);
    api
      .get<Partner>('/partners/lookup', { document: value })
      .then((found) => found.id !== partner?.id && setDuplicate(found))
      .catch(() => {
        if (personType !== 'company' || partner || !/^\d{14}$/.test(value)) return;
        api
          .get<CnpjLookup>(`/utils/cnpj/${value}`, undefined, { auth: false })
          .then((found) => {
            const fill = (field: 'name' | 'tradeName' | 'email' | 'phone', text: string | null | undefined) => {
              if (text && !form.getValues(field)) form.setValue(field, text, { shouldValidate: true, shouldDirty: true });
            };
            fill('name', found.legalName);
            fill('tradeName', found.tradeName);
            fill('email', found.email?.toLowerCase());
            fill('phone', found.phone ? maskPhone(found.phone) : null);
            const address = found.address;
            if (address?.street && form.getValues('addresses').length === 0) {
              addresses.append({
                ...emptyAddress(true),
                zipCode: address.zipCode ? maskCep(address.zipCode) : '',
                street: address.street ?? '',
                number: address.number ?? '',
                complement: address.complement ?? '',
                district: address.district ?? '',
                city: address.city ?? '',
                cityIbgeCode: address.cityIbgeCode ?? '',
                state: address.state ?? '',
              });
            }
            setNotice('Preenchemos os campos com os dados do CNPJ. Confira antes de salvar.');
          })
          .catch(() => undefined);
      });
  }, [document, personType, partner, form, addresses]);

  const save = useMutation({
    mutationFn: (values: PartnerValues) => {
      const body = valuesToBody(values);
      return partner ? api.put<void>(`/partners/${partner.id}`, { ...body, id: partner.id }).then(() => partner.id) : api.post<Partner>('/partners', body).then((created) => created.id);
    },
    onSuccess: (id) => {
      allowLeave();
      toast.success(partner ? 'Cadastro atualizado.' : 'Cadastro criado.');
      queryClient.invalidateQueries({ queryKey: ['partners'] });
      navigate(`/registry/partners/${id}`);
    },
    onError: (e) => {
      // A 409 of the database here is the unique document or code
      if (e instanceof ApiError && e.status === 409 && !e.problem.code) {
        setError('Já existe um cadastro com este CPF/CNPJ ou código.');
        return;
      }
      setError(applyApiErrors(form, e));
    },
  });

  const setDefault = (index: number) =>
    form.getValues('addresses').forEach((_, i) => form.setValue(`addresses.${i}.isDefault`, i === index, { shouldDirty: true }));

  const control = form.control;
  const backTo = partner ? `/registry/partners/${partner.id}` : '/registry/partners';

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit((values) => (setError(null), save.mutate(values)))} noValidate className="space-y-5">
        <PageToolbar
          title={partner ? `Editar ${partner.tradeName || partner.name}` : 'Novo cliente ou fornecedor'}
          actions={
            <>
              <Button asChild variant="outline">
                <Link to={backTo}>Cancelar</Link>
              </Button>
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <LoaderCircle className="size-4 animate-spin" />}
                Salvar
              </Button>
            </>
          }
        />
        <FormAlert message={error} onClose={() => setError(null)} />
        <FormAlert message={notice} variant="info" onClose={() => setNotice(null)} />
        {duplicate && (
          <FormAlert
            variant="info"
            onClose={() => setDuplicate(null)}
            message={
              <>
                Este documento já está cadastrado em <Link className="font-medium underline" to={`/registry/partners/${duplicate.id}`}>{duplicate.tradeName || duplicate.name}</Link>.
              </>
            }
          />
        )}

        <Card>
          <CardContent className="p-5 lg:p-7.5">
            <FormSection title="Identificação" description="Pessoa física ou jurídica, e o papel na empresa.">
              <SelectField control={control} name="personType" label="Tipo de pessoa" options={PERSON_TYPES} />
              <TextField
                control={control}
                name="document"
                label={personType === 'individual' ? 'CPF' : 'CNPJ'}
                mask={personType === 'individual' ? maskCpf : maskCnpj}
                placeholder={personType === 'individual' ? '000.000.000-00' : '00.000.000/0000-00'}
                description={personType === 'company' && !partner ? 'Com o CNPJ válido, buscamos os dados da empresa.' : undefined}
              />
              <TextField control={control} name="name" label={personType === 'individual' ? 'Nome completo' : 'Razão social'} className="sm:col-span-2" />
              <TextField control={control} name="tradeName" label={personType === 'individual' ? 'Apelido' : 'Nome fantasia'} />
              <TextField control={control} name="code" label="Código" description="Opcional: o código no seu sistema anterior." />
              {personType === 'individual' && <TextField control={control} name="birthDate" label="Nascimento" type="date" />}
              <div className="flex flex-wrap items-center gap-5 sm:col-span-2">
                <CheckboxField control={control} name="isCustomer" label="Cliente" />
                <CheckboxField control={control} name="isSupplier" label="Fornecedor" />
              </div>
              {form.formState.errors.isCustomer && <p className="-mt-2 text-sm text-destructive sm:col-span-2">{form.formState.errors.isCustomer.message}</p>}
            </FormSection>

            <FormSection title="Fiscal" description="Usados na emissão de notas.">
              <SelectField control={control} name="ieIndicator" label="Indicador de IE" options={IE_INDICATORS} />
              <TextField control={control} name="stateRegistration" label="Inscrição estadual" />
              <TextField control={control} name="municipalRegistration" label="Inscrição municipal" />
            </FormSection>

            <FormSection title="Contato">
              <TextField control={control} name="email" label="E-mail" type="email" className="sm:col-span-2" />
              <TextField control={control} name="phone" label="Telefone" mask={maskPhone} inputMode="tel" />
              <TextField control={control} name="mobile" label="Celular" mask={maskPhone} inputMode="tel" />
              <TextField control={control} name="whatsapp" label="WhatsApp" mask={maskPhone} inputMode="tel" />
            </FormSection>

            <FormSection title="Comercial" description="Condições padrão nas vendas para este cliente.">
              <DecimalField control={control} name="creditLimit" label="Limite de crédito" prefix="R$" />
              <SelectField
                control={control}
                name="defaultPaymentTermId"
                label="Condição de pagamento"
                empty="Nenhuma"
                options={(terms.data?.rows ?? []).filter((term) => term.active || term.id === partner?.defaultPaymentTermId).map((term) => ({ value: term.id, label: term.name }))}
              />
              <TextField control={control} name="tags" label="Etiquetas" placeholder="vip, atacado" description="Separadas por vírgula." className="sm:col-span-2" />
              <SwitchField control={control} name="active" label="Ativo" description="Inativos não aparecem nas vendas e compras." className="sm:col-span-2" />
            </FormSection>

            <FormSection
              title="Endereços"
              description="O padrão é usado nas vendas e nas notas."
              action={
                <Button type="button" variant="outline" size="sm" className="mt-3" onClick={() => addresses.append(emptyAddress(addresses.fields.length === 0))}>
                  <Plus /> Endereço
                </Button>
              }
            >
              {addresses.fields.length === 0 && <p className="text-sm text-muted-foreground sm:col-span-2">Nenhum endereço.</p>}
              {addresses.fields.map((field, index) => (
                <AddressFields key={field.id} form={form} index={index} onRemove={() => addresses.remove(index)} onDefault={() => setDefault(index)} />
              ))}
            </FormSection>

            <FormSection
              title="Contatos"
              description="Pessoas da empresa do cliente ou fornecedor."
              action={
                <Button type="button" variant="outline" size="sm" className="mt-3" onClick={() => contacts.append(emptyContact())}>
                  <Plus /> Contato
                </Button>
              }
            >
              {contacts.fields.length === 0 && <p className="text-sm text-muted-foreground sm:col-span-2">Nenhum contato.</p>}
              {contacts.fields.map((field, index) => (
                <div key={field.id} className="grid gap-4 rounded-lg border border-border p-4 sm:col-span-2 sm:grid-cols-2">
                  <div className="flex items-center justify-between sm:col-span-2">
                    <span className="text-sm font-medium text-foreground">Contato {index + 1}</span>
                    <Button type="button" variant="ghost" size="icon-sm" onClick={() => contacts.remove(index)} aria-label={`Remover o contato ${index + 1}`}>
                      <Trash2 />
                    </Button>
                  </div>
                  <TextField control={control} name={`contacts.${index}.name`} label="Nome" />
                  <TextField control={control} name={`contacts.${index}.role`} label="Cargo" />
                  <TextField control={control} name={`contacts.${index}.email`} label="E-mail" type="email" />
                  <TextField control={control} name={`contacts.${index}.phone`} label="Telefone" mask={maskPhone} inputMode="tel" />
                </div>
              ))}
            </FormSection>

            <FormSection title="Observações">
              <TextareaField control={control} name="notes" label="Observações" className="sm:col-span-2" rows={4} />
            </FormSection>
          </CardContent>
        </Card>
      </form>
    </Form>
  );
}

export function PartnerFormPage() {
  const { id } = useParams();
  const { company } = useAuth();
  const query = useQuery({
    queryKey: ['partners', company?.id, id],
    queryFn: ({ signal }) => api.get<Partner>(`/partners/${id}`, undefined, { signal }),
    enabled: !!id,
    staleTime: 0,
  });
  return (
    <div>
      {id && query.isLoading ? (
        <Skeleton className="h-96 w-full" />
      ) : id && query.isError ? (
        <FormAlert message="Cadastro não encontrado." />
      ) : (
        <PartnerForm key={id ?? 'new'} partner={query.data ?? null} />
      )}
    </div>
  );
}
