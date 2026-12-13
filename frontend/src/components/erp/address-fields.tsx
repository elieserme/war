/**
 * The address of a register (the company, a store): the fields, the CEP lookup that fills the
 * rest (GET /utils/cep/{cep}) and the conversions to and from the API.
 */
import { useEffect, useRef, useState } from 'react';
import type { Control, FieldValues, Path, UseFormReturn } from 'react-hook-form';
import { z } from 'zod';
import { api } from '@/api/client';
import { formatCep } from '@/shared/format';
import { maskCep } from '@/shared/masks';
import { TextField } from '@/components/erp/fields';

const digitsOf = (value: string) => value.replace(/\D/g, '');
const textOf = (value: string) => value.trim() || null;

export const addressShape = {
  zipCode: z.string().refine((value) => value === '' || digitsOf(value).length === 8, 'CEP com 8 dígitos.'),
  street: z.string().max(255),
  number: z.string().max(20),
  complement: z.string().max(255),
  district: z.string().max(255),
  city: z.string().max(255),
  cityIbgeCode: z.string().max(7),
  state: z.string().refine((value) => value === '' || /^[A-Za-z]{2}$/.test(value), 'UF com 2 letras.'),
};

export interface AddressValues {
  zipCode: string;
  street: string;
  number: string;
  complement: string;
  district: string;
  city: string;
  cityIbgeCode: string;
  state: string;
}

type Stored = { [K in keyof AddressValues]?: string | null };

export function addressValues(stored: Stored | null | undefined): AddressValues {
  return {
    zipCode: stored?.zipCode ? formatCep(stored.zipCode) : '',
    street: stored?.street ?? '',
    number: stored?.number ?? '',
    complement: stored?.complement ?? '',
    district: stored?.district ?? '',
    city: stored?.city ?? '',
    cityIbgeCode: stored?.cityIbgeCode ?? '',
    state: stored?.state ?? '',
  };
}

export function addressBody(values: AddressValues) {
  return {
    zipCode: digitsOf(values.zipCode) || null,
    street: textOf(values.street),
    number: textOf(values.number),
    complement: textOf(values.complement),
    district: textOf(values.district),
    city: textOf(values.city),
    cityIbgeCode: textOf(values.cityIbgeCode),
    state: values.state.trim().toUpperCase() || null,
  };
}

/** The CEP fills street, district, city, UF and the IBGE code; true while it looks. */
export function useCepLookup<T extends FieldValues & AddressValues>(form: UseFormReturn<T>) {
  const address = form as unknown as UseFormReturn<AddressValues>;
  const zipCode = digitsOf(address.watch('zipCode') ?? '');
  const looked = useRef(zipCode);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    if (zipCode.length !== 8 || looked.current === zipCode) return;
    looked.current = zipCode;
    setBusy(true);
    api
      .get<{ street: string; district: string; city: string; cityIbgeCode: string; state: string }>(`/utils/cep/${zipCode}`, undefined, { auth: false })
      .then((found) => {
        for (const field of ['street', 'district', 'city', 'state', 'cityIbgeCode'] as const) {
          address.setValue(field, found[field] ?? '', { shouldValidate: !!found[field], shouldDirty: true });
        }
      })
      .catch(() => address.setError('zipCode', { type: 'server', message: 'CEP não encontrado. Preencha o endereço.' }))
      .finally(() => setBusy(false));
  }, [zipCode, address]);
  return busy;
}

/** The address fields in two columns, with the CEP lookup. */
export function AddressFields<T extends FieldValues & AddressValues>({ form, disabled }: { form: UseFormReturn<T>; disabled?: boolean }) {
  const busy = useCepLookup(form);
  const control = form.control as unknown as Control<FieldValues>;
  const field = (name: keyof AddressValues) => name as Path<FieldValues>;
  return (
    <div className="grid gap-3 sm:grid-cols-2">
      <TextField control={control} name={field('zipCode')} label={busy ? 'CEP (buscando…)' : 'CEP'} mask={maskCep} inputMode="numeric" disabled={disabled} />
      <TextField control={control} name={field('state')} label="UF" maxLength={2} disabled={disabled} />
      <TextField className="sm:col-span-2" control={control} name={field('street')} label="Logradouro" disabled={disabled} />
      <TextField control={control} name={field('number')} label="Número" disabled={disabled} />
      <TextField control={control} name={field('complement')} label="Complemento" disabled={disabled} />
      <TextField control={control} name={field('district')} label="Bairro" disabled={disabled} />
      <TextField control={control} name={field('city')} label="Cidade" disabled={disabled} />
    </div>
  );
}
