/**
 * A fiscal document and what can be done with it (06 §5, 11 §4): its status and the messages of the
 * SEFAZ or the prefecture, the PDF and the XML, the public link, querying the provider again, the
 * e-mail and the cancellation; the QR code of an NFC-e. FiscalSection is the card of a service order
 * (its NFS-e) or of a sale (its NF-e or NFC-e): the issue and the latest one, followed every few
 * seconds while it waits.
 */
import { useEffect, useRef, useState } from 'react';
import QRCode from 'qrcode';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Ban, ExternalLink, FileCode, FilePen, FileText, LoaderCircle, Mail, ReceiptText, RefreshCw } from '@/components/icons';
import { Link } from 'react-router';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { openExternalTab, safeExternalUrl } from '@/shared/url';
import {
  cancelReasonProblem,
  correctionProblem,
  DOCUMENT_STATUS_LABEL,
  DOCUMENT_STATUS_VARIANT,
  documentTitle,
  EVENT_STATUS_LABEL,
  EVENT_STATUS_VARIANT,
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
import { ResubmitFiscalEvent } from './resubmit-fiscal-event';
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
export async function download(id: string, kind: 'pdf' | 'xml', of: 'fiscal-documents' | 'fiscal-events' = 'fiscal-documents') {
  try {
    await openExternalTab(async () => (await api.get<FiscalFile>(`/${of}/${encodeURIComponent(id)}/${kind}`)).url);
  } catch (error) {
    toast.error(errorMessage(error));
  }
}

/** The QR code of an authorized NFC-e, as the coupon prints it. */
export function NfceQrCode({ value, size = 160 }: { value: string; size?: number }) {
  const [image, setImage] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    QRCode.toDataURL(value, { margin: 1, width: size }).then(
      (data) => alive && setImage(data),
      () => alive && setImage(null),
    );
    return () => {
      alive = false;
    };
  }, [value, size]);
  return image ? <img src={image} alt="QR code da NFC-e" width={size} height={size} /> : null;
}

/** The detail and the actions of a document; onChange gets it as the API answered. */
export function FiscalDocumentDetail({ document: d, onChange }: { document: FiscalDocument; onChange: (next: FiscalDocument) => void }) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const reason = useRef('');
  const code = useRef('');
  const emails = useRef('');
  const correctionText = useRef('');
  const queryClient = useQueryClient();
  // The cartas de correção of an NF-e come with the reading of one; asked again while one is pending
  const withCorrections = d.kind === 'nfe' && hasFiles(d);
  const correctionsKey = ['fiscal-documents', d.id, 'corrections'];
  const full = useQuery({
    queryKey: correctionsKey,
    queryFn: ({ signal }) => api.get<FiscalDocument>(`/fiscal-documents/${d.id}`, undefined, { signal }),
    enabled: withCorrections,
    refetchInterval: (query) => (query.state.data?.corrections?.some((item) => item.status === 'pending') ? 5000 : false),
  });
  const corrections = full.data?.corrections ?? [];

  const correct = () => {
    correctionText.current = '';
    confirm({
      title: 'Carta de correção',
      description: (
        <span className="mt-2 block space-y-2">
          <span className="block">
            A correção vai à SEFAZ e vale a última enviada (até 20 por nota). Não corrige valores, impostos, a data, nem dados que mudem o
            emitente ou o destinatário: nesses casos, cancele ou emita uma nota de devolução.
          </span>
          <Label htmlFor="fiscal-correction">O que corrigir (15 a 1000 caracteres, uma linha)</Label>
          <Textarea id="fiscal-correction" maxLength={1000} onChange={(event) => (correctionText.current = event.target.value)} />
        </span>
      ),
      confirmLabel: 'Enviar correção',
      action: async () => {
        const problem = correctionProblem(correctionText.current);
        if (problem) throw new Error(problem);
        const text = correctionText.current.trim();
        try {
          const next = await api.post<FiscalDocument>(`/fiscal-documents/${d.id}/correction`, { text });
          queryClient.setQueryData(correctionsKey, next);
          toast.success('Carta de correção enviada à SEFAZ.');
        } catch (error) {
          // The worker may have lost the response after Core reserved the sequence.
          const latest = await full.refetch();
          const reserved = latest.data?.corrections?.find((item) =>
            item.text === text && !corrections.some((previous) => previous.id === item.id),
          );
          if (latest.isError || !reserved) throw error;
          if (reserved.status === 'registered') toast.success('Carta de correção registrada.');
          else if (reserved.status === 'pending') toast.info('Carta pendente. Use “Reenviar correção” para manter a sequência reservada.');
          else throw error;
        }
      },
    });
  };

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
            {d.kind === 'nfe'
              ? 'O cancelamento vai à SEFAZ (até 24 horas depois da autorização)'
              : d.kind === 'nfce'
                ? 'O cancelamento vai à SEFAZ (em muitos estados, só nos primeiros 30 minutos depois da autorização)'
                : 'O cancelamento vai à prefeitura'}{' '}
            e não pode ser desfeito.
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
        toast.success(next.status === 'cancelled' ? 'Nota cancelada.' : d.kind === 'nfse' ? 'Cancelamento enviado à prefeitura.' : 'Cancelamento enviado à SEFAZ.');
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
      {d.contingency && (
        <FormAlert variant="info" message="Emitida em contingência off-line pelo caixa, com a chave e o QR code impressos sem internet." />
      )}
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
      {d.kind === 'nfce' && d.status === 'authorized' && d.qrCode && (
        <div className="flex flex-col items-center gap-1">
          <NfceQrCode value={d.qrCode} />
          <span className="text-xs text-muted-foreground">Consulta pelo QR code ou pela chave de acesso</span>
        </div>
      )}
      {corrections.length > 0 && (
        <div className="space-y-2">
          <p className="font-medium text-foreground">Cartas de correção</p>
          <ul className="space-y-2">
            {[...corrections].reverse().map((item) => (
              <li key={item.id} className="space-y-1 rounded-md border border-border p-3">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="font-medium text-foreground">nº {item.sequence}</span>
                  <Badge variant={EVENT_STATUS_VARIANT[item.status]}>
                    {item.status === 'pending' && <LoaderCircle className="animate-spin" />}
                    {EVENT_STATUS_LABEL[item.status]}
                  </Badge>
                  <span className="ms-auto text-xs text-muted-foreground">{formatDateTime(item.createdAt)}</span>
                </div>
                <p className="text-foreground">{item.text}</p>
                {item.status !== 'registered' &&
                  item.messages.map((message, index) => (
                    <p key={index} className="text-xs text-destructive">
                      {message.code} {message.description}
                    </p>
                  ))}
                <ResubmitFiscalEvent event={item} queryKey={correctionsKey} />
                {item.status === 'registered' && (
                  <div className="flex gap-2">
                    <Button size="sm" variant="ghost" onClick={() => download(item.id, 'pdf', 'fiscal-events')}>
                      <FileText /> PDF
                    </Button>
                    <Button size="sm" variant="ghost" onClick={() => download(item.id, 'xml', 'fiscal-events')}>
                      <FileCode /> XML
                    </Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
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
              <FileText /> {d.kind === 'nfce' ? 'DANFE NFC-e' : 'PDF'}
            </Button>
            <Button size="sm" variant="outline" onClick={() => download(d.id, 'xml')}>
              <FileCode /> XML
            </Button>
          </>
        )}
        {safeExternalUrl(d.consultUrl) && (
          <Button asChild size="sm" variant="outline">
            <a href={safeExternalUrl(d.consultUrl)!} target="_blank" rel="noopener noreferrer">
              <ExternalLink /> Consulta na SEFAZ
            </a>
          </Button>
        )}
        {safeExternalUrl(d.linkUrl) && (
          <Button asChild size="sm" variant="outline">
            <a href={safeExternalUrl(d.linkUrl)!} target="_blank" rel="noopener noreferrer">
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
        {d.kind === 'nfe' && d.status === 'authorized' && can('fiscal.issue') && (
          <Button size="sm" variant="outline" onClick={correct}>
            <FilePen /> Carta de correção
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
 * the payments of the delivery) and the NF-e or the NFC-e of the products of a sale (one of them: rival). */
const SOURCES: Record<
  string,
  {
    kind: FiscalDocument['kind'];
    rival?: FiscalDocument['kind'];
    label: string;
    path: (id: string) => string;
    ready: readonly string[];
    sent: string;
    none: string;
    later: string;
    of: string;
  }
> = {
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
    rival: 'nfce',
  },
  sales_order_nfce: {
    kind: 'nfce',
    label: 'NFC-e',
    path: (id: string) => `/sales-orders/${id}/nfce`,
    ready: ['completed'],
    sent: 'NFC-e enviada à SEFAZ.',
    none: 'A NFC-e da venda ainda não foi emitida.',
    later: 'A NFC-e é emitida depois que a venda é concluída.',
    of: 'da venda',
    rival: 'nfe',
  },
};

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
  source: 'service_order' | 'service_order_nfe' | 'sales_order' | 'sales_order_nfce';
  sourceId: string;
  sourceStatus: string;
  warnings?: (settings: FiscalSettings) => string[];
}) {
  const config = SOURCES[source];
  const { can, company } = useAuth();
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const key = ['fiscal-documents', company?.id, 'source', sourceId];
  const settings = useQuery({
    queryKey: ['fiscal', 'settings'],
    queryFn: ({ signal }) => api.get<FiscalSettings>('/fiscal/settings', undefined, { signal }),
  });
  const documents = useQuery({
    queryKey: key,
    // All the notas of the source: the rival kind (the NF-e of a sale with an NFC-e) blocks the issue
    queryFn: ({ signal }) => api.get<FiscalDocument[]>('/fiscal-documents', { sourceId, size: 50 }, { signal }),
    // Polling reads local changes. Only an explicit refresh contacts the provider here.
    refetchInterval: (query) => (query.state.data?.some(isWaiting) ? 5000 : false),
  });
  const changed = (next: FiscalDocument) => {
    queryClient.setQueryData<FiscalDocument[]>(key, (list) => [next, ...(list ?? []).filter((item) => item.id !== next.id)]);
    queryClient.invalidateQueries({ queryKey: ['fiscal-documents'] });
  };
  const issue = useMutation({
    retry: false,
    mutationFn: () => api.post<FiscalDocument>(config.path(sourceId)),
    onSuccess: (next) => {
      setError(null);
      changed(next);
      if (next.status === 'pending') toast.success(config.sent);
      else if (next.status === 'authorized') toast.success(`${config.label} autorizada.`);
    },
    onError: async (e) => {
      setError(errorMessage(e));
      // A lost response can leave a committed invoice. Look it up before offering another issue.
      await queryClient.invalidateQueries({ queryKey: key });
    },
  });

  const all = documents.data ?? [];
  const list = all.filter((item) => item.kind === config.kind);
  const rival = all.find((item) => item.kind === config.rival && isLive(item));
  const latest = list[0];
  const enabled = settings.data?.[config.kind].enabled ?? false;
  if ((!enabled || rival) && list.length === 0) return null;
  const ready = config.ready.includes(sourceStatus);
  const canIssue = can('fiscal.issue') && documents.isSuccess && enabled && ready && !rival && !list.some(isLive);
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
