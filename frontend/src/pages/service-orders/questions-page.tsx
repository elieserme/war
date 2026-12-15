/**
 * The questionnaire of the opening of the orders (/settings/service-order-questions; 04 §11.4): the
 * questions each company asks when an order is opened, registered by who has
 * service_order_questions.create/update (the owner and the admin by default). A question is a
 * free text, a yes or no, or a choice among its options; the required ones must be answered to
 * open the order. A question already answered is deactivated rather than deleted.
 */
import type { ColumnDef, HeaderContext, RowData } from '@/components/erp/data-table/table';
import { useFieldArray, UseFormReturn, useWatch } from 'react-hook-form';
import { z } from 'zod';
import { Plus, X } from '@/components/icons';
import { ANSWER_TYPE_LABEL, ANSWER_TYPES, type ServiceOrderQuestion } from '@/api/service-orders';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { FormLabel } from '@/components/ui/form';
import { DataTableColumnHeader } from '@/components/erp/data-table';
import { SelectField, SwitchField, TextareaField, TextField } from '@/components/erp/fields';
import { ActiveBadge, RegisterPage } from '@/components/erp/register-page';
import { TrashPage } from '@/components/erp/trash-page';

const MAX_OPTIONS = 20;

export const questionSchema = z
  .object({
    question: z.string().trim().min(1, 'Informe a pergunta.').max(500, 'Até 500 caracteres.'),
    answerType: z.enum(['text', 'yes_no', 'choice']),
    options: z.array(z.object({ value: z.string().trim().max(100, 'Até 100 caracteres.') })),
    required: z.boolean(),
    position: z
      .string()
      .trim()
      .refine((value) => /^\d+$/.test(value) && Number(value) <= 9999, 'Ordem: de 0 a 9999.'),
    active: z.boolean(),
  })
  .superRefine((values, context) => {
    if (values.answerType !== 'choice') return;
    const options = values.options.map((option) => option.value.trim()).filter(Boolean);
    if (options.length < 2 || options.length > MAX_OPTIONS) {
      context.addIssue({ code: 'custom', path: ['options'], message: `Uma pergunta de escolha tem de 2 a ${MAX_OPTIONS} opções.` });
    }
    const seen = new Set<string>();
    for (const option of options) {
      if (seen.has(option.toLowerCase())) context.addIssue({ code: 'custom', path: ['options'], message: `A opção "${option}" está repetida.` });
      seen.add(option.toLowerCase());
    }
  });
export type QuestionValues = z.infer<typeof questionSchema>;

/** The body of POST/PUT /service-order-questions. */
export function questionBody(values: QuestionValues) {
  return {
    question: values.question.trim(),
    answerType: values.answerType,
    options: values.answerType === 'choice' ? values.options.map((option) => option.value.trim()).filter(Boolean) : [],
    required: values.required,
    position: Number(values.position),
    active: values.active,
  };
}

function QuestionOptions({ form }: { form: UseFormReturn<QuestionValues> }) {
  const options = useFieldArray({ control: form.control, name: 'options' });
  const answerType = useWatch({ control: form.control, name: 'answerType' });
  if (answerType !== 'choice') return null;
  const error = form.formState.errors.options?.root?.message ?? form.formState.errors.options?.message;
  return (
    <div className="space-y-2">
      <FormLabel>Opções</FormLabel>
      {options.fields.map((option, index) => (
        <div key={option.id} className="flex items-start gap-2">
          <TextField
            className="flex-1"
            control={form.control}
            name={`options.${index}.value`}
            label={<span className="sr-only">Opção {index + 1}</span>}
            placeholder={`Opção ${index + 1}`}
          />
          <Button type="button" variant="ghost" size="icon" className="mt-0.5" aria-label="Tirar a opção" onClick={() => options.remove(index)}>
            <X />
          </Button>
        </div>
      ))}
      {error && <p className="text-sm text-destructive">{error}</p>}
      <Button type="button" variant="outline" size="sm" disabled={options.fields.length >= MAX_OPTIONS} onClick={() => options.append({ value: '' })}>
        <Plus /> Opção
      </Button>
    </div>
  );
}

const head =
  (title: string) =>
  <T extends RowData>({ column }: HeaderContext<T, unknown>) => <DataTableColumnHeader column={column} title={title} />;

const columns: ColumnDef<ServiceOrderQuestion>[] = [
  { id: 'position', accessorKey: 'position', header: head('Ordem'), size: 90, enableSorting: true },
  {
    id: 'question',
    accessorKey: 'question',
    header: head('Pergunta'),
    cell: ({ row }) => (
      <span className="font-medium text-foreground">
        {row.original.question}
        {row.original.required && (
          <Badge variant="warning" className="ms-2">
            Obrigatória
          </Badge>
        )}
      </span>
    ),
    size: 380,
    enableSorting: true,
    meta: { cellClassName: 'whitespace-normal' },
  },
  {
    id: 'answerType',
    header: head('Resposta'),
    cell: ({ row }) => (
      <span className="text-muted-foreground">
        {ANSWER_TYPE_LABEL[row.original.answerType]}
        {row.original.answerType === 'choice' && `: ${row.original.options.join(', ')}`}
      </span>
    ),
    size: 280,
    meta: { cellClassName: 'whitespace-normal' },
  },
  { id: 'active', header: head('Situação'), cell: ({ row }) => <ActiveBadge active={row.original.active} feminine />, size: 100 },
];

export function ServiceOrderQuestionsPage() {
  return (
    <RegisterPage<ServiceOrderQuestion, QuestionValues>
      resource="/service-order-questions"
      permission="service_order_questions"
      trashPath="/settings/service-order-questions/trash"
      newLabel="Nova pergunta"
      titles={{ create: 'Nova pergunta', edit: 'Editar pergunta' }}
      dialogDescription="Perguntada na abertura de cada ordem de serviço, na web e no celular. Uma pergunta já respondida não é excluída: desative-a."
      article="A pergunta"
      saved={{ created: 'Pergunta criada.', updated: 'Pergunta atualizada.' }}
      columns={columns}
      defaultSort="position"
      searchPlaceholder="Pergunta"
      schema={questionSchema}
      defaults={(question) => ({
        question: question?.question ?? '',
        answerType: question?.answerType ?? 'text',
        options: question?.options.map((value) => ({ value })) ?? [{ value: '' }, { value: '' }],
        required: question?.required ?? false,
        position: String(question?.position ?? 0),
        active: question?.active ?? true,
      })}
      body={questionBody}
      fields={(form) => (
        <>
          <TextareaField control={form.control} name="question" label="Pergunta" rows={2} />
          <div className="grid gap-4 sm:grid-cols-3">
            <SelectField className="sm:col-span-2" control={form.control} name="answerType" label="Tipo de resposta" options={ANSWER_TYPES} />
            <TextField control={form.control} name="position" label="Ordem" inputMode="numeric" description="Menor aparece antes." />
          </div>
          <QuestionOptions form={form} />
          <SwitchField control={form.control} name="required" label="Obrigatória" description="A OS só é aberta com a resposta." />
          <SwitchField control={form.control} name="active" label="Ativa" description="Desligada: não é mais perguntada; as respostas dadas ficam nas OS." />
        </>
      )}
      nameOf={(question) => question.question}
    />
  );
}

export function ServiceOrderQuestionTrashPage() {
  return (
    <TrashPage<ServiceOrderQuestion>
      resource="/service-order-questions"
      title="Lixeira de perguntas"
      backTo="/settings/service-order-questions"
      describe={(question) => ({ name: question.question, detail: ANSWER_TYPE_LABEL[question.answerType] })}
    />
  );
}
