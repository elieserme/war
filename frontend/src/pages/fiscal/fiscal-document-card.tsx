/**
 * A fiscal document and what can be done with it (06 §5, 11 §4): its status and the messages of the
 * SEFAZ or the prefecture, the PDF and the XML, the public link, asking the ACBr API again, the
 * e-mail and the cancellation. FiscalSection is the card of a service order (its NFS-e) or of a sale
 * (its NF-e): the issue and the latest one, followed every few seconds while it waits.
 */
import { useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Ban, ExternalLink, FileCode, FileText, LoaderCircle, Mail, ReceiptText, RefreshCw } from 'lucide-react';
import { Link } from 'react-router-dom';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import {
  cancelReasonProblem,
  DOCUMENT_STATUS_LABEL,
  DOCUMENT_STATUS_VARIANT,
  documentTitle,
  type FiscalDocument,
  type FiscalFile,
  type FiscalSettings,
  hasFiles,
  isLive,
  isWaiting,
} from '@/api/fiscal';
import { useAuth } from '@/auth/auth-context';
import { formatDateTime, formatMoney } from '@/shared/format';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Textarea } from '@/components/ui/textarea';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';

export function DocumentBadge({ document }: { document: Pick<FiscalDocument, 'status'> }) {
  return (
    <Badge variant={DOCUMENT_STATUS_VARIANT[document.status]}>
      {isWaiting(document) && <LoaderCircle className="animate-spin" />}
      {DOCUMENT_STATUS_LABEL[document.status]}
    </Badge>
  );
}

/** Opens the temporary link of the PDF or the XML (the tab opened before the await, or it is blocked). */
async function download(id: string, kind: 'pdf' | 'xml') {
  const tab = window.open('', '_blank');
  try {
    const file = await api.get<FiscalFile>(`/fiscal-documents/${id}/${kind}`);
    if (tab) tab.location.href = file.url;
  } catch (error) {
    tab?.close();
    toast.error(errorMessage(error));
  }
}

/** The detail and the actions of a document; onChange gets it as the API answered. */
export function FiscalDocumentDetail({ document: d, onChange }: { document: FiscalDocument; onChange: (next: FiscalDocument) => void }) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const reason = useRef('');
  const code = useRef('');
  const emails = useRef('');

  const refresh = useMutation({
    mutationFn: () => api.post<FiscalDocument>(`/fiscal-documents/${d.id}/refresh`),
    onSuccess: onChange,
    onError: (error) => toast.error(errorMessage(error)),
  });

  const cancel = () => {
    reason.current = '';
    code.current = '';
    confirm({
      title: `Cancelar a ${documentTitle(d)}?`,
      description: (
        <span className="mt-2 block space-y-2">
          <span className="block">
            {d.kind === 'nfe' ? 'O cancelamento vai à SEFAZ (até 24 horas depois da autorização)' : 'O cancelamento vai à prefeitura'} e não pode ser desfeito.
          </span>
          <Label htmlFor="fiscal-cancel-reason">Motivo (15 a 255 caracteres)</Label>
          <Textarea id="fiscal-cancel-reason" maxLength={255} onChange={(event) => (reason.current = event.target.value)} />
          {d.kind === 'nfse' && (
            <>
              <Label htmlFor="fiscal-cancel-code">Código do cancelamento (se a prefeitura pedir)</Label>
              <Input id="fiscal-cancel-code" maxLength={10} onChange={(event) => (code.current = event.target.value)} />
            </>
          )}
        </span>
      ),
      confirmLabel: 'Cancelar nota',
      destructive: true,
      action: async () => {
        const problem = cancelReasonProblem(reason.current);
        if (problem) throw new Error(problem);
        const next = await api.post<FiscalDocument>(`/fiscal-documents/${d.id}/cancel`, {
          reason: reason.current.trim(),
          code: code.current.trim() || null,
        });
        onChange(next);
        toast.success(next.status === 'cancelled' ? 'Nota cancelada.' : 'Cancelamento enviado à prefeitura.');
      },
    });
  };

  const email = () => {
    emails.current = '';
    confirm({
      title: 'Enviar a nota por e-mail',
      description: (
        <span className="mt-2 block space-y-2">
          <Label htmlFor="fiscal-email">E-mails, separados por vírgula (vazio: o e-mail do cliente)</Label>
          <Input id="fiscal-email" type="text" onChange={(event) => (emails.current = event.target.value)} />
        </span>
      ),
      confirmLabel: 'Enviar',
      action: async () => {
        const list = emails.current
          .split(/[,;\s]+/)
          .map((item) => item.trim())
          .filter(Boolean);
        await api.post(`/fiscal-documents/${d.id}/email`, { emails: list });
        toast.success('Nota enviada por e-mail.');
      },
    });
  };

  return (
    <div className="space-y-3 text-sm">
      {d.environment === 'homologacao' && <FormAlert variant="info" message="Emitida em homologação: sem valor fiscal." />}
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-medium text-foreground">{documentTitle(d)}</span>
        <DocumentBadge document={d} />
      </div>
      <dl className="grid grid-cols-2 gap-x-4 gap-y-1.5 text-muted-foreground">
        <dt>Valor</dt>
        <dd className="text-end font-medium text-foreground">{formatMoney(d.amount)}</dd>
        {d.customerName && (
          <>
            <dt>Cliente</dt>
            <dd className="truncate text-end text-foreground">{d.customerName}</dd>
          </>
        )}
        {d.verificationCode && (
          <>
            <dt>Código de verificação</dt>
            <dd className="text-end font-mono text-foreground">{d.verificationCode}</dd>
          </>
        )}
        {d.accessKey && (
          <>
            <dt>Chave de acesso</dt>
            <dd className="break-all text-end font-mono text-xs text-foreground">{d.accessKey}</dd>
          </>
        )}
        <dt>{d.authorizedAt ? 'Autorizada em' : 'Enviada em'}</dt>
        <dd className="text-end text-foreground">{formatDateTime(d.authorizedAt ?? d.createdAt)}</dd>
        {d.cancelledAt && (
          <>
            <dt>Cancelada em</dt>
            <dd className="text-end text-foreground">{formatDateTime(d.cancelledAt)}</dd>
          </>
        )}
      </dl>
      {d.cancelReason && <p className="text-muted-foreground">Motivo do cancelamento: {d.cancelReason}</p>}
      {d.messages.length > 0 && (
        <ul className={d.status === 'rejected' || d.status === 'error' ? 'space-y-1 rounded-md bg-destructive/10 p-3 text-destructive' : 'space-y-1 rounded-md bg-muted p-3'}>
          {d.messages.map((message, index) => (
            <li key={index}>
              {message.code && <span className="font-mono text-xs">{message.code} </span>}
              {message.description}
              {message.correction && <span className="block text-xs opacity-80">{message.correction}</span>}
            </li>
          ))}
        </ul>
      )}
      <div className="flex flex-wrap gap-2">
        {hasFiles(d) && (
          <>
            <Button size="sm" variant="outline" onClick={() => download(d.id, 'pdf')}>
              <FileText /> PDF
            </Button>
            <Button size="sm" variant="outline" onClick={() => download(d.id, 'xml')}>
              <FileCode /> XML
            </Button>
          </>
        )}
        {d.linkUrl && (
          <Button asChild size="sm" variant="outline">
            <a href={d.linkUrl} target="_blank" rel="noreferrer">
              <ExternalLink /> Consulta pública
            </a>
          </Button>
        )}
        {isWaiting(d) && can('fiscal.issue') && (
          <Button size="sm" variant="outline" disabled={refresh.isPending} onClick={() => refresh.mutate()}>
            <RefreshCw className={refresh.isPending ? 'animate-spin' : undefined} /> Consultar agora
          </Button>
        )}
        {d.status === 'authorized' && can('fiscal.issue') && (
          <Button size="sm" variant="outline" onClick={email}>
            <Mail /> E-mail
          </Button>
        )}
        {d.status === 'authorized' && can('fiscal.manage') && (
          <Button size="sm" variant="ghost" className="text-destructive" onClick={cancel}>
            <Ban /> Cancelar
          </Button>
        )}
      </div>
    </div>
  );
}

/** What each source issues: the NFS-e of the services of an OS, the NF-e of its parts (once delivered, with
 * the payments of the delivery) and the NF-e of the products of a sale. */
const SOURCES = {
  service_order: {
    kind: 'nfse',
    label: 'NFS-e',
    path: (id: string) => `/service-orders/${id}/nfse`,
    ready: ['completed', 'delivered'],
    sent: 'NFS-e enviada à prefeitura.',
    none: 'A NFS-e dos serviços ainda não foi emitida.',
    later: 'A NFS-e é emitida depois que a OS é concluída.',
    of: 'da OS',
  },
  service_order_nfe: {
    kind: 'nfe',
    label: 'NF-e das peças',
    path: (id: string) => `/service-orders/${id}/nfe`,
    ready: ['delivered'],
    sent: 'NF-e enviada à SEFAZ.',
    none: 'A NF-e das peças ainda não foi emitida.',
    later: 'A NF-e das peças é emitida depois que a OS é entregue, com os pagamentos da entrega.',
    of: 'da OS',
  },
  sales_order: {
    kind: 'nfe',
    label: 'NF-e',
    path: (id: string) => `/sales-orders/${id}/nfe`,
    ready: ['completed'],
    sent: 'NF-e enviada à SEFAZ.',
    none: 'A NF-e dos produtos ainda não foi emitida.',
    later: 'A NF-e é emitida depois que a venda é concluída.',
    of: 'da venda',
  },
} as const;

/** The card of the nota of a service order (NFS-e) or of a sale (NF-e), shown when its emission is on. */
/**
 * The nota of a sale or an order. warnings are shown while it can still be issued (for the NFS-e
 * of an order: services without a código de serviço, or with different ones); they receive the
 * settings, as they may depend on the defaults.
 */
export function FiscalSection({
  source,
  sourceId,
  sourceStatus,
  warnings,
}: {
  source: keyof typeof SOURCES;
  sourceId: string;
  sourceStatus: string;
  warnings?: (settings: FiscalSettings) => string[];
}) {
  const config = SOURCES[source];
  const { can, company } = useAuth();
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const key = ['fiscal-documents', company?.id, 'source', sourceId, config.kind];
  const settings = useQuery({
    queryKey: ['fiscal', 'settings'],
    queryFn: ({ signal }) => api.get<FiscalSettings>('/fiscal/settings', undefined, { signal }),
  });
  const documents = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => api.get<FiscalDocument[]>('/fiscal-documents', { sourceId, kind: config.kind }, { signal }),
    // While it waits for the SEFAZ or the prefecture the job asks every 30 s; the screen follows it
    refetchInterval: (query) => (query.state.data?.some(isWaiting) ? 5000 : false),
  });
  const changed = (next: FiscalDocument) => {
    queryClient.setQueryData<FiscalDocument[]>(key, (list) => [next, ...(list ?? []).filter((item) => item.id !== next.id)]);
    queryClient.invalidateQueries({ queryKey: ['fiscal-documents'] });
  };
  const issue = useMutation({
    mutationFn: () => api.post<FiscalDocument>(config.path(sourceId)),
    onSuccess: (next) => {
      setError(null);
      changed(next);
      if (next.status === 'pending') toast.success(config.sent);
      else if (next.status === 'authorized') toast.success(`${config.label} autorizada.`);
    },
    onError: (e) => setError(errorMessage(e)),
  });

  const list = documents.data ?? [];
  const latest = list[0];
  const enabled = settings.data?.[config.kind].enabled ?? false;
  if (!enabled && list.length === 0) return null;
  const ready = (config.ready as readonly string[]).includes(sourceStatus);
  const canIssue = can('fiscal.issue') && enabled && ready && !list.some(isLive);
  const notices = settings.data && enabled && !list.some(isLive) ? (warnings?.(settings.data) ?? []) : [];

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <ReceiptText className="size-4" /> {config.label}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        {error && <FormAlert message={error} onClose={() => setError(null)} />}
        {notices.map((notice) => (
          <Alert key={notice}>
            <AlertTriangle />
            <AlertDescription>{notice}</AlertDescription>
          </Alert>
        ))}
        {latest ? <FiscalDocumentDetail document={latest} onChange={changed} /> : <p className="text-sm text-muted-foreground">{ready ? config.none : config.later}</p>}
        <div className="flex flex-wrap items-center gap-3">
          {canIssue && (
            <Button size="sm" disabled={issue.isPending} onClick={() => issue.mutate()}>
              {issue.isPending ? <LoaderCircle className="animate-spin" /> : <ReceiptText />} {latest ? 'Emitir de novo' : `Emitir ${config.label}`}
            </Button>
          )}
          {list.length > 1 && (
            <Link to={`/fiscal/documents?sourceId=${sourceId}`} className="text-sm text-primary underline-offset-4 hover:underline">
              Ver as {list.length} notas {config.of}
            </Link>
          )}
        </div>
      </CardContent>
    </Card>
  );
}
