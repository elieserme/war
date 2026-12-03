/**
 * Configurações > Contratos (/settings/contracts; 04 §8.1): the editor of the contract of the
 * service order (printed when the order is opened, for the customer to sign) and of the contract
 * of sale (printed with the A4 sale). Each company may personalize the text of each one; without
 * that, the text of the platform is used. The fields ({{cliente.nome}}...) are put at the cursor
 * from the list beside the text, and the API fills them with the data of the order or of the sale
 * when it is printed; the preview fills them with examples. "Voltar ao padrão" deletes the text of
 * the company (it goes to the trash). Who has contract_templates.create/update edits; .read sees.
 */
import { useMemo, useRef, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import {
  CONTRACT_KINDS,
  type ContractDefault,
  type ContractKind,
  type ContractTemplate,
  groupFields,
  useContractDefaults,
  useContractTemplates,
} from '@/api/contracts';
import { useAuth } from '@/auth/auth-context';
import { useUnsavedChanges } from '@/hooks/use-unsaved-changes';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { boldAt, fillContract, insertAt, type TextEdit, titleAt, unknownFields } from '@/shared/contracts';
import { LoaderCircle, Save, TextBold, TextHeading, Undo2 } from '@/components/icons';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { Tooltip, TooltipContent, TooltipTrigger } from '@/components/ui/tooltip';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { ContractText } from '@/components/erp/contract-text';
import { FormAlert } from '@/components/erp/form-alert';

export function ContractsPage() {
  const templates = useContractTemplates();
  const defaults = useContractDefaults();
  const [kind, setKind] = useState<ContractKind>('service_order');
  const [dirty, setDirty] = useState<Record<string, boolean>>({});
  useUnsavedChanges(Object.values(dirty).some(Boolean));

  const error = templates.error ?? defaults.error;
  return (
    <div>
      <PageToolbar title="Contratos" description="O texto dos contratos que o cliente assina. Os campos entre chaves são preenchidos na impressão." />
      {error ? (
        <FormAlert message={errorMessage(error)} />
      ) : !templates.data || !defaults.data ? (
        <Skeleton className="h-96" />
      ) : (
        <Tabs value={kind} onValueChange={(value) => setKind(value as ContractKind)}>
          <TabsList>
            {CONTRACT_KINDS.map((item) => (
              <TabsTrigger key={item.value} value={item.value}>
                {item.label}
                {dirty[item.value] && <span className="size-1.5 rounded-full bg-primary" aria-label="não salvo" />}
              </TabsTrigger>
            ))}
          </TabsList>
          {CONTRACT_KINDS.map((item) => {
            const template = templates.data.find((row) => row.kind === item.value);
            const fallback = defaults.data.find((row) => row.kind === item.value);
            if (!fallback) return null;
            // Both stay mounted, so a change not saved survives a switch of the tab
            return (
              <div key={item.value} hidden={kind !== item.value}>
                <ContractEditor
                  key={`${template?.id ?? 'default'}:${template?.body ?? ''}:${template?.name ?? ''}`}
                  description={item.description}
                  template={template}
                  fallback={fallback}
                  onDirty={(value) => setDirty((current) => (current[item.value] === value ? current : { ...current, [item.value]: value }))}
                />
              </div>
            );
          })}
        </Tabs>
      )}
    </div>
  );
}

function ContractEditor({
  description,
  template,
  fallback,
  onDirty,
}: {
  description: string;
  template: ContractTemplate | undefined;
  fallback: ContractDefault;
  onDirty: (dirty: boolean) => void;
}) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const saved = template ?? fallback;
  const [name, setName] = useState(saved.name);
  const [body, setBody] = useState(saved.body);
  const textarea = useRef<HTMLTextAreaElement>(null);
  const editable = template ? can('contract_templates.update') : can('contract_templates.create');
  const changed = name !== saved.name || body !== saved.body;
  const keys = useMemo(() => fallback.fields.map((field) => field.key), [fallback.fields]);
  const unknown = unknownFields(body, keys);
  const examples = useMemo(() => Object.fromEntries(fallback.fields.map((field) => [field.key, field.example])), [fallback.fields]);
  const groups = useMemo(() => groupFields(fallback.fields), [fallback.fields]);

  const report = (nextName: string, nextBody: string) => onDirty(nextName !== saved.name || nextBody !== saved.body);
  const apply = (edit: TextEdit) => {
    setBody(edit.text);
    report(name, edit.text);
    requestAnimationFrame(() => {
      textarea.current?.focus();
      textarea.current?.setSelectionRange(edit.start, edit.end);
    });
  };
  const selection = () => {
    const element = textarea.current;
    return element ? [element.selectionStart, element.selectionEnd] : [body.length, body.length];
  };

  const done = async () => {
    onDirty(false);
    await queryClient.invalidateQueries({ queryKey: ['contract-templates'] });
  };
  const save = useMutation({
    mutationFn: () => {
      const values = { kind: fallback.kind, name: name.trim(), body: body.trim() };
      return template ? api.put(`/contract-templates/${template.id}`, values) : api.post('/contract-templates', values);
    },
    onSuccess: async () => {
      await done();
      toast.success('Contrato salvo.');
    },
  });
  const restore = useMutation({
    mutationFn: () => api.delete(`/contract-templates/${template!.id}`),
    onSuccess: async () => {
      await done();
      toast.success('O contrato voltou ao texto padrão.');
    },
  });

  const toDefault = async () => {
    if (!template) {
      setName(fallback.name);
      setBody(fallback.body);
      onDirty(false);
      return;
    }
    const ok = await confirm({
      title: 'Voltar ao contrato padrão?',
      description: 'O texto personalizado vai para a lixeira, de onde pode ser restaurado. As próximas impressões usam o texto padrão.',
      confirmLabel: 'Voltar ao padrão',
      destructive: true,
    });
    if (ok) restore.mutate();
  };

  const fieldErrors = save.error instanceof ApiError ? save.error.fieldErrors : {};
  const failure = save.error ?? restore.error;
  const message = failure && !Object.keys(fieldErrors).length ? errorMessage(failure) : null;
  const busy = save.isPending || restore.isPending;
  const canSave = editable && changed && !!name.trim() && !!body.trim() && unknown.length === 0 && !busy;
  const differsFromDefault = !!template || body !== fallback.body || name !== fallback.name;

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted-foreground">
          {description}{' '}
          {template ? <Badge variant="secondary">Personalizado</Badge> : <Badge variant="outline">Padrão da plataforma</Badge>}
        </p>
        {editable && (
          <div className="flex gap-2">
            <Button type="button" variant="outline" disabled={busy || !differsFromDefault || (!!template && !can('contract_templates.delete'))} onClick={toDefault}>
              {restore.isPending ? <LoaderCircle className="animate-spin" /> : <Undo2 />} Voltar ao padrão
            </Button>
            <Button type="button" disabled={!canSave} onClick={() => save.mutate()}>
              {save.isPending ? <LoaderCircle className="animate-spin" /> : <Save />} Salvar
            </Button>
          </div>
        )}
      </div>
      {message && <FormAlert message={message} />}
      <div className="grid items-start gap-4 xl:grid-cols-2">
        <Card>
          <CardHeader>
            <CardTitle>Texto</CardTitle>
            <CardDescription>
              Uma linha que começa com <code># </code> é um título, <code>**assim**</code> fica em negrito e uma linha em branco separa os parágrafos.
            </CardDescription>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="space-y-2">
              <Label htmlFor={`contract-name-${fallback.kind}`}>Título do contrato</Label>
              <Input
                id={`contract-name-${fallback.kind}`}
                value={name}
                maxLength={255}
                readOnly={!editable}
                onChange={(event) => {
                  setName(event.target.value);
                  report(event.target.value, body);
                }}
              />
              {fieldErrors.name?.[0] && <p className="text-sm text-destructive">{fieldErrors.name[0]}</p>}
            </div>
            <div className="space-y-2">
              <div className="flex items-center justify-between gap-2">
                <Label htmlFor={`contract-body-${fallback.kind}`}>Texto do contrato</Label>
                {editable && (
                  <div className="flex gap-1">
                    <ToolButton label="Título (a linha do cursor)" onClick={() => apply(titleAt(body, selection()[0]))}>
                      <TextHeading />
                    </ToolButton>
                    <ToolButton label="Negrito (o texto selecionado)" onClick={() => apply(boldAt(body, ...(selection() as [number, number])))}>
                      <TextBold />
                    </ToolButton>
                  </div>
                )}
              </div>
              <Textarea
                ref={textarea}
                id={`contract-body-${fallback.kind}`}
                className="min-h-[28rem] font-mono text-sm leading-relaxed"
                value={body}
                maxLength={50000}
                readOnly={!editable}
                spellCheck
                onChange={(event) => {
                  setBody(event.target.value);
                  report(name, event.target.value);
                }}
              />
              {unknown.length > 0 && (
                <p className="text-sm text-destructive">
                  Campo desconhecido: {unknown.join(', ')}. Use os campos da lista abaixo.
                </p>
              )}
              {fieldErrors.body?.[0] && <p className="text-sm text-destructive">{fieldErrors.body[0]}</p>}
            </div>
            <div className="space-y-3">
              <div>
                <div className="text-sm font-medium">Campos</div>
                <p className="text-sm text-muted-foreground">
                  {editable ? 'Clique para pôr o campo no cursor. Na impressão, ele recebe o dado da OS ou da venda.' : 'Na impressão, cada campo recebe o dado da OS ou da venda.'}
                </p>
              </div>
              {groups.map((group) => (
                <div key={group.label} className="space-y-1.5">
                  <div className="text-xs font-medium uppercase text-muted-foreground">{group.label}</div>
                  <div className="flex flex-wrap gap-1.5">
                    {group.fields.map((field) => (
                      <Tooltip key={field.key}>
                        <TooltipTrigger asChild>
                          <Button
                            type="button"
                            variant="outline"
                            size="sm"
                            disabled={!editable}
                            onClick={() => apply(insertAt(body, ...(selection() as [number, number]), `{{${field.key}}}`))}
                          >
                            {field.label}
                          </Button>
                        </TooltipTrigger>
                        <TooltipContent>
                          {`{{${field.key}}}`} — ex.: {field.example}
                        </TooltipContent>
                      </Tooltip>
                    ))}
                  </div>
                </div>
              ))}
            </div>
          </CardContent>
        </Card>
        <Card className="xl:sticky xl:top-4">
          <CardHeader>
            <CardTitle>Pré-visualização</CardTitle>
            <CardDescription>Com dados de exemplo; a impressão usa os da OS ou da venda.</CardDescription>
          </CardHeader>
          <CardContent>
            <div className="max-h-[75vh] overflow-auto rounded-md border bg-white p-6 text-[12px] leading-relaxed text-black shadow-inner">
              <div className="mb-3 text-center text-base font-bold">{name || 'Sem título'}</div>
              <ContractText body={fillContract(body, examples)} />
              <div className="mt-10 grid grid-cols-2 gap-10 text-center">
                <div className="border-t border-black pt-1">{examples['empresa.nome']}</div>
                <div className="border-t border-black pt-1">{examples['cliente.nome']}</div>
              </div>
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}

function ToolButton({ label, onClick, children }: { label: string; onClick: () => void; children: React.ReactNode }) {
  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <Button type="button" variant="ghost" size="icon" className="size-8" aria-label={label} onClick={onClick}>
          {children}
        </Button>
      </TooltipTrigger>
      <TooltipContent>{label}</TooltipContent>
    </Tooltip>
  );
}
