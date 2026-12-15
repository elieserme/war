/**
 * The registers of the company that were only in the admin (10 §6, P1): stores, warehouses,
 * units, brands, colors, payment methods and terms, and the chart of accounts. Each is a
 * RegisterPage (a list with the dialog of new and edit, delete and trash).
 */
import { useMemo } from 'react';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { formatCnpj, isValidCnpj, normalizeCnpj } from '@/shared/documents';
import { decimalText, formatPercent, formatPhone, parseDecimal } from '@/shared/format';
import type { Schema } from '@/api/types';
import { AddressFields, addressBody, addressShape, addressValues } from '@/components/erp/address-fields';
import { DRE_GROUP, optionsOf, PAYMENT_METHOD_KIND } from '@/shared/labels';
import { maskCnpj, maskPhone } from '@/shared/masks';
import { useQuery } from '@tanstack/react-query';
import type { ColumnDef, HeaderContext, RowData } from '@/components/erp/data-table/table';
import { Plus, X } from '@/components/icons';
import { useFieldArray, UseFormReturn } from 'react-hook-form';
import { z } from 'zod';
import { useStore } from '@/providers/store-provider';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { FormLabel } from '@/components/ui/form';
import { DataTableColumnHeader } from '@/components/erp/data-table';
import {
  DecimalField,
  SelectField,
  SwitchField,
  TextareaField,
  TextField,
} from '@/components/erp/fields';
import { ActiveBadge, RegisterPage } from '@/components/erp/register-page';
import { TrashPage } from '@/components/erp/trash-page';

const text = (value: string) => value.trim() || null;
const integer = (label: string, min: number, max: number) =>
  z
    .string()
    .trim()
    .refine(
      (value) =>
        /^\d+$/.test(value) && Number(value) >= min && Number(value) <= max,
      `${label}: de ${min} a ${max}.`,
    );
/** The header of a column, sortable when the column is. */
const head =
  (title: string) =>
  <T extends RowData>({ column }: HeaderContext<T, unknown>) => (
    <DataTableColumnHeader column={column} title={title} />
  );

// ---- Lojas

export type Store = Schema<'Store'>;

const storeSchema = z.object({
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  cnpj: z
    .string()
    .refine(
      (value) => value.trim() === '' || isValidCnpj(normalizeCnpj(value)),
      'CNPJ inválido.',
    ),
  openingHours: z.string().max(500, 'Até 500 caracteres.'),
  isHeadquarters: z.boolean(),
  stateRegistration: z.string().max(30),
  email: z.string().trim().refine((value) => value === '' || z.email().safeParse(value).success, 'E-mail inválido.'),
  phone: z.string().max(20),
  ...addressShape,
});

const storeColumns: ColumnDef<Store>[] = [
  {
    id: 'name',
    accessorKey: 'name',
    header: head('Loja'),
    cell: ({ row }) => (
      <span className="font-medium text-foreground">{row.original.name}</span>
    ),
    size: 320,
    enableSorting: true,
  },
  {
    id: 'cnpj',
    header: head('CNPJ'),
    cell: ({ row }) =>
      row.original.cnpj ? formatCnpj(row.original.cnpj) : '—',
    size: 200,
  },
];

export function StoresPage() {
  return (
    <RegisterPage<Store, z.infer<typeof storeSchema>>
      resource="/stores"
      permission="stores"
      trashPath="/settings/stores/trash"
      newLabel="Nova loja"
      titles={{ create: 'Nova loja', edit: 'Editar loja' }}
      dialogDescription="Uma loja nova já ganha um depósito principal."
      article="A loja"
      saved={{ created: 'Loja criada.', updated: 'Loja atualizada.' }}
      columns={storeColumns}
      defaultSort="name"
      search={false}
      schema={storeSchema}
      defaults={(store) => ({
        name: store?.name ?? '',
        cnpj: store?.cnpj ? formatCnpj(store.cnpj) : '',
        openingHours: store?.openingHours ?? '',
        isHeadquarters: store?.isHeadquarters ?? false,
        stateRegistration: store?.stateRegistration ?? '',
        email: store?.email ?? '',
        phone: store?.phone ? formatPhone(store.phone) : '',
        ...addressValues(store),
      })}
      body={(values) => ({
        name: values.name.trim(),
        cnpj: values.cnpj.trim() ? normalizeCnpj(values.cnpj) : null,
        openingHours: text(values.openingHours),
        isHeadquarters: values.isHeadquarters,
        stateRegistration: text(values.stateRegistration),
        email: text(values.email),
        phone: values.phone.replace(/\D/g, '') || null,
        ...addressBody(values),
      })}
      fields={(form) => (
        <>
          <TextField
            control={form.control}
            name="name"
            label="Nome"
            autoFocus
          />
          <TextField
            control={form.control}
            name="cnpj"
            label="CNPJ (opcional)"
            mask={maskCnpj}
            inputMode="text"
            description="Quando a loja tem CNPJ próprio (filial)."
          />
          <TextareaField
            control={form.control}
            name="openingHours"
            label="Horário de funcionamento (opcional)"
            rows={3}
            description="Sai impresso na ordem de serviço e no orçamento. Ex.: Seg a sex, 8h às 18h · Sáb, 8h às 12h"
          />
          <SwitchField
            control={form.control}
            name="isHeadquarters"
            label="Matriz"
            description="Só uma loja é a matriz: marcar esta tira a marca da outra."
          />
          <div className="grid gap-3 sm:grid-cols-2">
            <TextField control={form.control} name="stateRegistration" label="Inscrição estadual" />
            <TextField control={form.control} name="phone" label="Telefone" mask={maskPhone} inputMode="tel" />
            <TextField className="sm:col-span-2" control={form.control} name="email" label="E-mail" inputMode="email" />
          </div>
          <p className="text-xs text-muted-foreground">
            Endereço da loja: sai nos documentos dela. Em branco, eles trazem só o da empresa.
          </p>
          <AddressFields form={form} />
        </>
      )}
      nameOf={(store) => store.name}
    />
  );
}

export function StoreTrashPage() {
  return (
    <TrashPage<Store>
      resource="/stores"
      title="Lixeira de lojas"
      backTo="/settings/stores"
      describe={(store) => ({
        name: store.name,
        detail: store.cnpj ? formatCnpj(store.cnpj) : undefined,
      })}
    />
  );
}

// ---- Depósitos

export interface Warehouse {
  id: string;
  storeId: string;
  code: string;
  name: string;
  isDefault: boolean;
  allowSale: boolean;
  active: boolean;
}

const warehouseSchema = z.object({
  storeId: z.string().min(1, 'Escolha a loja.'),
  code: z.string().trim().min(1, 'Informe o código.').max(20),
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  isDefault: z.boolean(),
  allowSale: z.boolean(),
  active: z.boolean(),
});

export function WarehousesPage() {
  const { stores } = useStore();
  const columns = useMemo<ColumnDef<Warehouse>[]>(
    () => [
      {
        id: 'code',
        accessorKey: 'code',
        header: head('Código'),
        size: 110,
        enableSorting: true,
      },
      {
        id: 'name',
        accessorKey: 'name',
        header: head('Depósito'),
        cell: ({ row }) => (
          <span className="font-medium text-foreground">
            {row.original.name}
            {row.original.isDefault && (
              <Badge variant="primary" className="ms-2">
                Padrão
              </Badge>
            )}
          </span>
        ),
        size: 260,
        enableSorting: true,
      },
      {
        id: 'store',
        header: head('Loja'),
        cell: ({ row }) =>
          stores.find((store) => store.id === row.original.storeId)?.name ??
          '—',
        size: 200,
      },
      {
        id: 'allowSale',
        header: head('Vende'),
        cell: ({ row }) => (row.original.allowSale ? 'Sim' : 'Não'),
        size: 90,
      },
      {
        id: 'active',
        header: head('Situação'),
        cell: ({ row }) => <ActiveBadge active={row.original.active} />,
        size: 100,
      },
    ],
    [stores],
  );
  return (
    <RegisterPage<Warehouse, z.infer<typeof warehouseSchema>>
      resource="/warehouses"
      permission="warehouses"
      trashPath="/settings/warehouses/trash"
      newLabel="Novo depósito"
      titles={{ create: 'Novo depósito', edit: 'Editar depósito' }}
      article="O depósito"
      saved={{ created: 'Depósito criado.', updated: 'Depósito atualizado.' }}
      columns={columns}
      defaultSort="code"
      searchPlaceholder="Código ou nome"
      schema={warehouseSchema}
      defaults={(warehouse) => ({
        storeId: warehouse?.storeId ?? stores[0]?.id ?? '',
        code: warehouse?.code ?? '',
        name: warehouse?.name ?? '',
        isDefault: warehouse?.isDefault ?? false,
        allowSale: warehouse?.allowSale ?? true,
        active: warehouse?.active ?? true,
      })}
      body={(values) => ({
        ...values,
        code: values.code.trim(),
        name: values.name.trim(),
      })}
      fields={(form) => (
        <>
          <SelectField
            control={form.control}
            name="storeId"
            label="Loja"
            options={stores.map((store) => ({
              value: store.id,
              label: store.name,
            }))}
          />
          <div className="grid gap-4 sm:grid-cols-3">
            <TextField
              control={form.control}
              name="code"
              label="Código"
              placeholder="D02"
            />
            <TextField
              className="sm:col-span-2"
              control={form.control}
              name="name"
              label="Nome"
              autoFocus
            />
          </div>
          <SwitchField
            control={form.control}
            name="isDefault"
            label="Padrão da loja"
            description="De onde saem as vendas da loja."
          />
          <SwitchField
            control={form.control}
            name="allowSale"
            label="Vende"
            description="Desligado: só guarda (ex.: assistência, avariados)."
          />
          <SwitchField control={form.control} name="active" label="Ativo" />
        </>
      )}
      nameOf={(warehouse) => warehouse.name}
    />
  );
}

export function WarehouseTrashPage() {
  return (
    <TrashPage<Warehouse>
      resource="/warehouses"
      title="Lixeira de depósitos"
      backTo="/settings/warehouses"
      describe={(warehouse) => ({
        name: warehouse.name,
        detail: warehouse.code,
      })}
    />
  );
}

// ---- Unidades

export interface Unit {
  id: string;
  code: string;
  description: string;
  decimals: number;
}

const unitSchema = z.object({
  code: z.string().trim().min(1, 'Informe a sigla.').max(10),
  description: z.string().trim().min(1, 'Informe a descrição.').max(255),
  decimals: integer('Casas decimais', 0, 4),
});

const unitColumns: ColumnDef<Unit>[] = [
  {
    id: 'code',
    accessorKey: 'code',
    header: head('Sigla'),
    cell: ({ row }) => (
      <span className="font-medium text-foreground">{row.original.code}</span>
    ),
    size: 110,
    enableSorting: true,
  },
  {
    id: 'description',
    accessorKey: 'description',
    header: head('Descrição'),
    size: 300,
    enableSorting: true,
  },
  {
    id: 'decimals',
    header: head('Casas decimais'),
    cell: ({ row }) => row.original.decimals,
    size: 140,
  },
];

export function UnitsPage() {
  return (
    <RegisterPage<Unit, z.infer<typeof unitSchema>>
      resource="/units"
      permission="units"
      trashPath="/registry/units/trash"
      newLabel="Nova unidade"
      titles={{ create: 'Nova unidade', edit: 'Editar unidade' }}
      article="A unidade"
      saved={{ created: 'Unidade criada.', updated: 'Unidade atualizada.' }}
      columns={unitColumns}
      defaultSort="code"
      searchPlaceholder="Sigla ou descrição"
      schema={unitSchema}
      defaults={(unit) => ({
        code: unit?.code ?? '',
        description: unit?.description ?? '',
        decimals: String(unit?.decimals ?? 0),
      })}
      body={(values) => ({
        code: values.code.trim(),
        description: values.description.trim(),
        decimals: Number(values.decimals),
      })}
      fields={(form) => (
        <div className="grid gap-4 sm:grid-cols-3">
          <TextField
            control={form.control}
            name="code"
            label="Sigla"
            placeholder="UN"
            autoFocus
          />
          <TextField
            className="sm:col-span-2"
            control={form.control}
            name="description"
            label="Descrição"
            placeholder="Unidade"
          />
          <TextField
            className="sm:col-span-3"
            control={form.control}
            name="decimals"
            label="Casas decimais"
            inputMode="numeric"
            description="0 para unidades inteiras; até 4 (ex.: 3 para kg)."
          />
        </div>
      )}
      nameOf={(unit) => unit.code}
    />
  );
}

export function UnitTrashPage() {
  return (
    <TrashPage<Unit>
      resource="/units"
      title="Lixeira de unidades"
      backTo="/registry/units"
      describe={(unit) => ({ name: unit.code, detail: unit.description })}
    />
  );
}

// ---- Marcas e modelos

export interface Brand {
  id: string;
  name: string;
  models: { id: string; name: string }[];
}

const brandSchema = z.object({
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  models: z.array(
    z.object({
      id: z.string(),
      name: z.string().trim().min(1, 'Informe o modelo.').max(255),
    }),
  ),
});
type BrandValues = z.infer<typeof brandSchema>;

function BrandModels({ form }: { form: UseFormReturn<BrandValues> }) {
  const models = useFieldArray({ control: form.control, name: 'models' });
  return (
    <div className="space-y-2">
      <FormLabel>Modelos</FormLabel>
      {models.fields.map((model, index) => (
        <div key={model.id} className="flex items-start gap-2">
          <TextField
            className="flex-1"
            control={form.control}
            name={`models.${index}.name`}
            label={<span className="sr-only">Modelo {index + 1}</span>}
            placeholder="Nome do modelo"
          />
          <Button
            type="button"
            variant="ghost"
            size="icon"
            className="mt-2"
            aria-label="Tirar o modelo"
            onClick={() => models.remove(index)}
          >
            <X />
          </Button>
        </div>
      ))}
      <Button
        type="button"
        variant="outline"
        size="sm"
        onClick={() => models.append({ id: '', name: '' })}
      >
        <Plus /> Modelo
      </Button>
    </div>
  );
}

const brandColumns: ColumnDef<Brand>[] = [
  {
    id: 'name',
    accessorKey: 'name',
    header: head('Marca'),
    cell: ({ row }) => (
      <span className="font-medium text-foreground">{row.original.name}</span>
    ),
    size: 240,
    enableSorting: true,
  },
  {
    id: 'models',
    header: head('Modelos'),
    cell: ({ row }) => (
      <span className="text-muted-foreground">
        {row.original.models.map((model) => model.name).join(', ') || '—'}
      </span>
    ),
    size: 420,
    meta: { cellClassName: 'whitespace-normal' },
  },
];

export function BrandsPage() {
  return (
    <RegisterPage<Brand, BrandValues>
      resource="/brands"
      permission="brands"
      trashPath="/registry/brands/trash"
      newLabel="Nova marca"
      titles={{ create: 'Nova marca', edit: 'Editar marca' }}
      dialogDescription="As marcas e modelos dos equipamentos das ordens de serviço e dos produtos."
      article="A marca"
      saved={{ created: 'Marca criada.', updated: 'Marca atualizada.' }}
      columns={brandColumns}
      defaultSort="name"
      search={false}
      schema={brandSchema}
      defaults={(brand) => ({
        name: brand?.name ?? '',
        models:
          brand?.models.map((model) => ({ id: model.id, name: model.name })) ??
          [],
      })}
      body={(values) => ({
        name: values.name.trim(),
        models: values.models.map((model) => ({
          ...(model.id ? { id: model.id } : {}),
          name: model.name.trim(),
        })),
      })}
      fields={(form) => (
        <>
          <TextField
            control={form.control}
            name="name"
            label="Nome"
            autoFocus
          />
          <BrandModels form={form} />
        </>
      )}
      nameOf={(brand) => brand.name}
    />
  );
}

export function BrandTrashPage() {
  return (
    <TrashPage<Brand>
      resource="/brands"
      title="Lixeira de marcas"
      backTo="/registry/brands"
      describe={(brand) => ({
        name: brand.name,
        detail: brand.models?.map((model) => model.name).join(', '),
      })}
    />
  );
}

// ---- Cores

export interface Color {
  id: string;
  name: string;
  rgb: string | null;
}

const colorSchema = z.object({
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  hasRgb: z.boolean(),
  rgb: z.string(),
});

const colorColumns: ColumnDef<Color>[] = [
  {
    id: 'name',
    accessorKey: 'name',
    header: head('Cor'),
    cell: ({ row }) => (
      <span className="flex items-center gap-2.5 font-medium text-foreground">
        <span
          className="size-4 shrink-0 rounded-full border border-border"
          style={{ background: row.original.rgb ?? 'transparent' }}
        />
        {row.original.name}
      </span>
    ),
    size: 300,
    enableSorting: true,
  },
  {
    id: 'rgb',
    header: head('Código'),
    cell: ({ row }) => row.original.rgb ?? '—',
    size: 140,
  },
];

export function ColorsPage() {
  return (
    <RegisterPage<Color, z.infer<typeof colorSchema>>
      resource="/colors"
      permission="colors"
      trashPath="/registry/colors/trash"
      newLabel="Nova cor"
      titles={{ create: 'Nova cor', edit: 'Editar cor' }}
      article="A cor"
      saved={{ created: 'Cor criada.', updated: 'Cor atualizada.' }}
      columns={colorColumns}
      defaultSort="name"
      search={false}
      schema={colorSchema}
      defaults={(color) => ({
        name: color?.name ?? '',
        hasRgb: Boolean(color?.rgb),
        rgb: color?.rgb ?? '#000000',
      })}
      body={(values) => ({
        name: values.name.trim(),
        rgb: values.hasRgb ? values.rgb : null,
      })}
      fields={(form) => (
        <>
          <TextField
            control={form.control}
            name="name"
            label="Nome"
            autoFocus
          />
          <SwitchField
            control={form.control}
            name="hasRgb"
            label="Mostrar a cor"
            description="Uma amostra ao lado do nome."
          />
          {form.watch('hasRgb') && (
            <TextField
              control={form.control}
              name="rgb"
              label="Cor"
              type="color"
              className="w-24"
            />
          )}
        </>
      )}
      nameOf={(color) => color.name}
    />
  );
}

export function ColorTrashPage() {
  return (
    <TrashPage<Color>
      resource="/colors"
      title="Lixeira de cores"
      backTo="/registry/colors"
      describe={(color) => ({
        name: color.name,
        detail: color.rgb ?? undefined,
      })}
    />
  );
}

// ---- Formas de pagamento

export interface PaymentMethod {
  id: string;
  name: string;
  kind: string;
  feePercent: string;
  daysToSettle: number;
  maxInstallments: number;
  financialAccountId: string | null;
  generatesReceivable: boolean;
  allowsChange: boolean;
  availableInPos: boolean;
  sortOrder: number;
  active: boolean;
}

const methodSchema = z.object({
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  kind: z.string().min(1, 'Escolha o tipo.'),
  feePercent: z.string().refine((value) => {
    const parsed = parseDecimal(value || '0');
    return parsed !== null && Number(parsed) >= 0 && Number(parsed) <= 100;
  }, 'De 0 a 100.'),
  daysToSettle: integer('Dias', 0, 365),
  maxInstallments: integer('Parcelas', 1, 48),
  financialAccountId: z.string(),
  generatesReceivable: z.boolean(),
  allowsChange: z.boolean(),
  availableInPos: z.boolean(),
  sortOrder: integer('Ordem', 0, 9999),
  active: z.boolean(),
});

interface AccountOption {
  id: string;
  name: string;
}

function useAccounts() {
  const { company, can } = useAuth();
  return (
    useQuery({
      queryKey: ['financial-accounts', company?.id, 'options'],
      queryFn: () =>
        api.get<AccountOption[]>('/financial-accounts', {
          size: 500,
          sort: 'name',
        }),
      enabled: can('financial_accounts.read'),
    }).data ?? []
  );
}

export function PaymentMethodsPage() {
  const accounts = useAccounts();
  const columns = useMemo<ColumnDef<PaymentMethod>[]>(
    () => [
      {
        id: 'name',
        accessorKey: 'name',
        header: head('Forma'),
        cell: ({ row }) => (
          <span className="font-medium text-foreground">
            {row.original.name}
          </span>
        ),
        size: 240,
        enableSorting: true,
      },
      {
        id: 'kind',
        accessorKey: 'kind',
        header: head('Tipo'),
        cell: ({ row }) =>
          PAYMENT_METHOD_KIND[row.original.kind] ?? row.original.kind,
        size: 170,
        enableSorting: true,
      },
      {
        id: 'feePercent',
        header: head('Taxa'),
        cell: ({ row }) => formatPercent(row.original.feePercent),
        size: 90,
      },
      {
        id: 'daysToSettle',
        header: head('Recebe em'),
        cell: ({ row }) =>
          row.original.daysToSettle
            ? `${row.original.daysToSettle} dias`
            : 'Na hora',
        size: 110,
      },
      {
        id: 'account',
        header: head('Conta'),
        cell: ({ row }) =>
          accounts.find(
            (account) => account.id === row.original.financialAccountId,
          )?.name ?? '—',
        size: 180,
      },
      {
        id: 'active',
        header: head('Situação'),
        cell: ({ row }) => (
          <ActiveBadge active={row.original.active} feminine />
        ),
        size: 100,
      },
    ],
    [accounts],
  );
  return (
    <RegisterPage<PaymentMethod, z.infer<typeof methodSchema>>
      resource="/payment-methods"
      permission="payment_methods"
      trashPath="/settings/payment-methods/trash"
      newLabel="Nova forma"
      titles={{
        create: 'Nova forma de pagamento',
        edit: 'Editar forma de pagamento',
      }}
      article="A forma de pagamento"
      saved={{
        created: 'Forma de pagamento criada.',
        updated: 'Forma de pagamento atualizada.',
      }}
      columns={columns}
      defaultSort="sortOrder"
      searchPlaceholder="Nome"
      schema={methodSchema}
      dialogClassName="sm:max-w-xl"
      defaults={(method) => ({
        name: method?.name ?? '',
        kind: method?.kind ?? 'pix',
        feePercent: decimalText(method?.feePercent ?? '0'),
        daysToSettle: String(method?.daysToSettle ?? 0),
        maxInstallments: String(method?.maxInstallments ?? 1),
        financialAccountId: method?.financialAccountId ?? '',
        generatesReceivable: method?.generatesReceivable ?? false,
        allowsChange: method?.allowsChange ?? false,
        availableInPos: method?.availableInPos ?? true,
        sortOrder: String(method?.sortOrder ?? 0),
        active: method?.active ?? true,
      })}
      body={(values) => ({
        ...values,
        name: values.name.trim(),
        feePercent: parseDecimal(values.feePercent || '0') ?? '0',
        daysToSettle: Number(values.daysToSettle),
        maxInstallments: Number(values.maxInstallments),
        sortOrder: Number(values.sortOrder),
        financialAccountId: values.financialAccountId || null,
      })}
      fields={(form) => (
        <div className="grid gap-4 sm:grid-cols-2">
          <TextField
            className="sm:col-span-2"
            control={form.control}
            name="name"
            label="Nome"
            autoFocus
          />
          <SelectField
            control={form.control}
            name="kind"
            label="Tipo"
            options={optionsOf(PAYMENT_METHOD_KIND)}
          />
          <SelectField
            control={form.control}
            name="financialAccountId"
            label="Conta que recebe"
            empty="Nenhuma"
            options={accounts.map((account) => ({
              value: account.id,
              label: account.name,
            }))}
          />
          <DecimalField
            control={form.control}
            name="feePercent"
            label="Taxa (%)"
            description="Da maquininha ou do banco."
          />
          <TextField
            control={form.control}
            name="daysToSettle"
            label="Recebe em (dias)"
            inputMode="numeric"
            description="0: na hora."
          />
          <TextField
            control={form.control}
            name="maxInstallments"
            label="Parcelas, no máximo"
            inputMode="numeric"
          />
          <TextField
            control={form.control}
            name="sortOrder"
            label="Ordem no PDV"
            inputMode="numeric"
          />
          <SwitchField
            className="sm:col-span-2"
            control={form.control}
            name="generatesReceivable"
            label="Gera conta a receber"
            description="Ex.: crediário, boleto: o valor entra quando o cliente paga."
          />
          <SwitchField
            className="sm:col-span-2"
            control={form.control}
            name="allowsChange"
            label="Dá troco"
            description="Ex.: dinheiro."
          />
          <SwitchField
            className="sm:col-span-2"
            control={form.control}
            name="availableInPos"
            label="Aparece no PDV"
          />
          <SwitchField
            className="sm:col-span-2"
            control={form.control}
            name="active"
            label="Ativa"
          />
        </div>
      )}
      nameOf={(method) => method.name}
    />
  );
}

export function PaymentMethodTrashPage() {
  return (
    <TrashPage<PaymentMethod>
      resource="/payment-methods"
      title="Lixeira de formas de pagamento"
      backTo="/settings/payment-methods"
      describe={(method) => ({
        name: method.name,
        detail: PAYMENT_METHOD_KIND[method.kind],
      })}
    />
  );
}

// ---- Condições de pagamento

export interface PaymentTerm {
  id: string;
  name: string;
  installments: { days: number; percent: string }[];
  active: boolean;
}

const termSchema = z
  .object({
    name: z.string().trim().min(1, 'Informe o nome.').max(255),
    installments: z
      .array(
        z.object({
          days: integer('Dias', 0, 3650),
          percent: z
            .string()
            .refine(
              (value) => Number(parseDecimal(value) ?? NaN) > 0,
              'Maior que zero.',
            ),
        }),
      )
      .min(1, 'Ao menos uma parcela.')
      .max(48, 'No máximo 48 parcelas.'),
    active: z.boolean(),
  })
  .refine(
    (values) =>
      Math.abs(
        values.installments.reduce(
          (sum, item) => sum + Number(parseDecimal(item.percent) ?? 0),
          0,
        ) - 100,
      ) < 0.005,
    {
      message: 'As parcelas somam 100%.',
      path: ['installments'],
    },
  );
type TermValues = z.infer<typeof termSchema>;

function TermInstallments({ form }: { form: UseFormReturn<TermValues> }) {
  const installments = useFieldArray({
    control: form.control,
    name: 'installments',
  });
  const error =
    form.formState.errors.installments?.root?.message ??
    form.formState.errors.installments?.message;
  const split = () => {
    const count = installments.fields.length;
    const base = Math.floor(10000 / count) / 100;
    form.setValue(
      'installments',
      form.getValues('installments').map((item, index) => ({
        ...item,
        percent: decimalText(
          index === count - 1
            ? (100 - base * (count - 1)).toFixed(2)
            : base.toFixed(2),
        ),
      })),
      { shouldValidate: true },
    );
  };
  return (
    <div className="space-y-2">
      <FormLabel>Parcelas</FormLabel>
      <div className="flex gap-2 text-xs text-muted-foreground" aria-hidden>
        <span className="w-6" />
        <span className="flex-1">Dias</span>
        <span className="flex-1">% do total</span>
        <span className="w-9" />
      </div>
      {installments.fields.map((item, index) => (
        <div key={item.id} className="flex items-start gap-2">
          <span className="mt-2.5 w-6 text-sm text-muted-foreground">
            {index + 1}ª
          </span>
          <TextField
            className="flex-1"
            control={form.control}
            name={`installments.${index}.days`}
            label={<span className="sr-only">Dias</span>}
            inputMode="numeric"
            placeholder="Dias"
          />
          <DecimalField
            className="flex-1"
            control={form.control}
            name={`installments.${index}.percent`}
            label={<span className="sr-only">Percentual</span>}
            placeholder="%"
          />
          <Button
            type="button"
            variant="ghost"
            size="icon"
            className="mt-0.5"
            aria-label="Tirar a parcela"
            disabled={installments.fields.length === 1}
            onClick={() => installments.remove(index)}
          >
            <X />
          </Button>
        </div>
      ))}
      {error && <p className="text-sm text-destructive">{error}</p>}
      <div className="flex gap-2">
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={() => {
            const last = form.getValues('installments').at(-1);
            installments.append({
              days: String(last ? Number(last.days) + 30 : 0),
              percent: '',
            });
          }}
        >
          <Plus /> Parcela
        </Button>
        <Button type="button" variant="ghost" size="sm" onClick={split}>
          Dividir igual
        </Button>
      </div>
      <p className="text-xs text-muted-foreground">
        Dias contados da venda; os percentuais somam 100%. À vista: uma parcela
        de 0 dias.
      </p>
    </div>
  );
}

const termColumns: ColumnDef<PaymentTerm>[] = [
  {
    id: 'name',
    accessorKey: 'name',
    header: head('Condição'),
    cell: ({ row }) => (
      <span className="font-medium text-foreground">{row.original.name}</span>
    ),
    size: 260,
    enableSorting: true,
  },
  {
    id: 'installments',
    header: head('Parcelas (dias)'),
    cell: ({ row }) =>
      row.original.installments.map((item) => item.days).join(' / '),
    size: 240,
  },
  {
    id: 'active',
    header: head('Situação'),
    cell: ({ row }) => <ActiveBadge active={row.original.active} feminine />,
    size: 100,
  },
];

export function PaymentTermsPage() {
  return (
    <RegisterPage<PaymentTerm, TermValues>
      resource="/payment-terms"
      permission="payment_terms"
      trashPath="/settings/payment-terms/trash"
      newLabel="Nova condição"
      titles={{
        create: 'Nova condição de pagamento',
        edit: 'Editar condição de pagamento',
      }}
      article="A condição de pagamento"
      saved={{ created: 'Condição criada.', updated: 'Condição atualizada.' }}
      columns={termColumns}
      defaultSort="name"
      searchPlaceholder="Nome"
      schema={termSchema}
      defaults={(term) => ({
        name: term?.name ?? '',
        installments: term?.installments.map((item) => ({
          days: String(item.days),
          percent: decimalText(item.percent),
        })) ?? [{ days: '0', percent: '100' }],
        active: term?.active ?? true,
      })}
      body={(values) => ({
        name: values.name.trim(),
        installments: values.installments.map((item) => ({
          days: Number(item.days),
          percent: parseDecimal(item.percent),
        })),
        active: values.active,
      })}
      fields={(form) => (
        <>
          <TextField
            control={form.control}
            name="name"
            label="Nome"
            placeholder="30/60/90"
            autoFocus
          />
          <TermInstallments form={form} />
          <SwitchField control={form.control} name="active" label="Ativa" />
        </>
      )}
      nameOf={(term) => term.name}
    />
  );
}

export function PaymentTermTrashPage() {
  return (
    <TrashPage<PaymentTerm>
      resource="/payment-terms"
      title="Lixeira de condições de pagamento"
      backTo="/settings/payment-terms"
      describe={(term) => ({
        name: term.name,
        detail: term.installments?.map((item) => item.days).join(' / '),
      })}
    />
  );
}

// ---- Plano de contas

export interface FinancialCategory {
  id: string;
  parentId: string | null;
  code: string | null;
  name: string;
  kind: 'income' | 'expense';
  dreGroup: string | null;
  isSystem: boolean;
  active: boolean;
}

const KIND = { income: 'Receita', expense: 'Despesa' };

const categorySchema = z.object({
  kind: z.string().min(1),
  parentId: z.string(),
  code: z.string().max(50),
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  dreGroup: z.string(),
  active: z.boolean(),
});

function useCategories() {
  const { company } = useAuth();
  return (
    useQuery({
      queryKey: ['financial-categories', company?.id, 'options'],
      queryFn: () =>
        api.get<FinancialCategory[]>('/financial-categories', {
          size: 1000,
          sort: 'code',
        }),
    }).data ?? []
  );
}

export function FinancialCategoriesPage() {
  const categories = useCategories();
  const columns = useMemo<ColumnDef<FinancialCategory>[]>(
    () => [
      {
        id: 'code',
        accessorKey: 'code',
        header: head('Código'),
        cell: ({ row }) => row.original.code ?? '—',
        size: 110,
        enableSorting: true,
      },
      {
        id: 'name',
        accessorKey: 'name',
        header: head('Categoria'),
        cell: ({ row }) => {
          const parent = categories.find(
            (category) => category.id === row.original.parentId,
          );
          return (
            <div className="min-w-0">
              <div className="truncate font-medium text-foreground">
                {row.original.name}
              </div>
              {parent && (
                <div className="truncate text-xs text-muted-foreground">
                  em {parent.name}
                </div>
              )}
            </div>
          );
        },
        size: 300,
        enableSorting: true,
      },
      {
        id: 'kind',
        accessorKey: 'kind',
        header: head('Tipo'),
        cell: ({ row }) => (
          <Badge
            variant={row.original.kind === 'income' ? 'success' : 'warning'}
          >
            {KIND[row.original.kind]}
          </Badge>
        ),
        size: 110,
        enableSorting: true,
      },
      {
        id: 'dreGroup',
        header: head('Linha do DRE'),
        cell: ({ row }) =>
          row.original.dreGroup ? DRE_GROUP[row.original.dreGroup] : '—',
        size: 220,
      },
      {
        id: 'active',
        header: head('Situação'),
        cell: ({ row }) => (
          <ActiveBadge active={row.original.active} feminine />
        ),
        size: 100,
      },
    ],
    [categories],
  );
  return (
    <RegisterPage<FinancialCategory, z.infer<typeof categorySchema>>
      resource="/financial-categories"
      permission="financial_categories"
      trashPath="/settings/financial-categories/trash"
      newLabel="Nova categoria"
      titles={{ create: 'Nova categoria', edit: 'Editar categoria' }}
      dialogDescription="As categorias classificam as contas a pagar e a receber e montam o DRE."
      article="A categoria"
      saved={{ created: 'Categoria criada.', updated: 'Categoria atualizada.' }}
      columns={columns}
      defaultSort="code"
      searchPlaceholder="Código ou nome"
      schema={categorySchema}
      dialogClassName="sm:max-w-lg"
      defaults={(category) => ({
        kind: category?.kind ?? 'expense',
        parentId: category?.parentId ?? '',
        code: category?.code ?? '',
        name: category?.name ?? '',
        dreGroup: category?.dreGroup ?? '',
        active: category?.active ?? true,
      })}
      body={(values) => ({
        kind: values.kind,
        parentId: values.parentId || null,
        code: text(values.code),
        name: values.name.trim(),
        dreGroup: values.dreGroup || null,
        active: values.active,
      })}
      fields={(form, row) => {
        const kind = form.watch('kind');
        const parents = categories.filter(
          (category) => category.kind === kind && category.id !== row?.id,
        );
        return (
          <div className="grid gap-4 sm:grid-cols-3">
            <SelectField
              className="sm:col-span-3"
              control={form.control}
              name="kind"
              label="Tipo"
              options={optionsOf(KIND)}
              disabled={row?.isSystem}
            />
            <SelectField
              className="sm:col-span-3"
              control={form.control}
              name="parentId"
              label="Dentro de"
              empty="Nenhuma (categoria raiz)"
              options={parents.map((category) => ({
                value: category.id,
                label: [category.code, category.name].filter(Boolean).join(' '),
              }))}
              disabled={row?.isSystem}
            />
            <TextField
              control={form.control}
              name="code"
              label="Código"
              placeholder="2.05"
            />
            <TextField
              className="sm:col-span-2"
              control={form.control}
              name="name"
              label="Nome"
              autoFocus
            />
            <SelectField
              className="sm:col-span-3"
              control={form.control}
              name="dreGroup"
              label="Linha do DRE"
              empty="Nenhuma"
              options={optionsOf(DRE_GROUP)}
            />
            <SwitchField
              className="sm:col-span-3"
              control={form.control}
              name="active"
              label="Ativa"
              description="Inativa não aparece para lançar."
            />
          </div>
        );
      }}
      nameOf={(category) => category.name}
      locked={(category) => category.isSystem}
    />
  );
}

export function FinancialCategoryTrashPage() {
  return (
    <TrashPage<FinancialCategory>
      resource="/financial-categories"
      title="Lixeira do plano de contas"
      backTo="/settings/financial-categories"
      describe={(category) => ({
        name: category.name,
        detail: [category.code, KIND[category.kind]]
          .filter(Boolean)
          .join(' · '),
      })}
    />
  );
}
