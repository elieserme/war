/**
 * Suporte (04 §15): the tickets of the user (all of the company with support.manage), a new
 * ticket with its files, and a ticket as a conversation with the support team, answered below.
 * A closed ticket takes a reply until reopenUntil (7 days), which reopens it; after that, a new
 * ticket.
 */
import { useMemo, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { ArrowLeft, FileText, Headset, LifeBuoy, LoaderCircle, Paperclip, Plus, Send, X } from '@/components/icons';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import {
  CATEGORY_LABEL,
  FILE_ACCEPT,
  MAX_FILES,
  TICKET_CATEGORIES,
  TICKET_STATUS,
  canReply,
  filesProblem,
  formatSize,
  messageForm,
  type SupportMessage,
  type SupportTicket,
  type SupportTicketDetail,
  type TicketCategory,
} from '@/api/support';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { formatDate, formatDateTime } from '@/shared/format';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Textarea } from '@/components/ui/textarea';
import { DataTable, DataTableColumnHeader } from '@/components/erp/data-table';
import { FormAlert } from '@/components/erp/form-alert';
import { StatusBadge } from '@/components/erp/status-badge';
import { PageToolbar } from '@/layouts/app/components/page-header';

const LIST_KEY = 'support/tickets';

const STATUS_FILTERS = [
  { value: 'all', label: 'Todos' },
  { value: 'open', label: 'Abertos' },
  { value: 'waiting_user', label: 'Aguardando você' },
  { value: 'waiting_support', label: 'Com o suporte' },
  { value: 'closed', label: 'Encerrados' },
];

export function SupportPage() {
  const navigate = useNavigate();
  const { can } = useAuth();
  const manager = can('support.manage');
  const [status, setStatus] = useState('all');
  const [opening, setOpening] = useState(false);
  const columns = useMemo<ColumnDef<SupportTicket>[]>(
    () => [
      { id: 'number', header: ({ column }) => <DataTableColumnHeader column={column} title="Nº" />, cell: ({ row }) => <span className="font-medium text-foreground">#{row.original.number}</span>, size: 80 },
      {
        id: 'subject',
        header: ({ column }) => <DataTableColumnHeader column={column} title="Assunto" />,
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="truncate font-medium text-foreground">{row.original.subject}</div>
            <div className="text-xs text-muted-foreground">{CATEGORY_LABEL[row.original.category]}</div>
          </div>
        ),
        size: 360,
      },
      ...(manager ? [{ id: 'user', header: ({ column }) => <DataTableColumnHeader column={column} title="Aberto por" />, cell: ({ row }) => row.original.user?.name ?? '—', size: 180 } as ColumnDef<SupportTicket>] : []),
      { id: 'lastMessageAt', header: ({ column }) => <DataTableColumnHeader column={column} title="Última atividade" />, cell: ({ row }) => formatDateTime(row.original.lastMessageAt), size: 160 },
      { id: 'status', header: ({ column }) => <DataTableColumnHeader column={column} title="Situação" />, cell: ({ row }) => <StatusBadge status={row.original.status} label={TICKET_STATUS[row.original.status]} />, size: 150 },
    ],
    [manager],
  );
  return (
    <div>
      <PageToolbar
        title="Suporte"
        description={manager ? 'Os chamados da empresa com a nossa equipe de suporte.' : 'Os seus chamados com a nossa equipe de suporte.'}
        actions={
          <Button onClick={() => setOpening(true)}>
            <Plus /> Novo chamado
          </Button>
        }
      />
      <DataTable<SupportTicket>
        resource="/support/tickets"
        columns={columns}
        searchPlaceholder="Assunto ou número"
        baseFilters={status === 'all' ? undefined : { status }}
        toolbar={
          <Select value={status} onValueChange={setStatus}>
            <SelectTrigger className="w-44" aria-label="Situação">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {STATUS_FILTERS.map((item) => (
                <SelectItem key={item.value} value={item.value}>
                  {item.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        }
        onRowClick={(row) => navigate(`/support/${row.id}`)}
      />
      <NewTicketDialog open={opening} onOpenChange={setOpening} />
    </div>
  );
}

/** The files chosen for a message, with a button to add more and one to remove each. */
function FilePicker({ files, onChange, disabled }: { files: File[]; onChange: (files: File[]) => void; disabled?: boolean }) {
  const input = useRef<HTMLInputElement>(null);
  return (
    <div className="space-y-2">
      <input
        ref={input}
        type="file"
        multiple
        accept={FILE_ACCEPT}
        className="hidden"
        aria-label="Anexar arquivos"
        onChange={(event) => {
          onChange([...files, ...Array.from(event.target.files ?? [])]);
          event.target.value = '';
        }}
      />
      {files.length > 0 && (
        <ul className="flex flex-wrap gap-2">
          {files.map((file, index) => (
            <li key={`${file.name}-${index}`} className="flex max-w-full items-center gap-1.5 rounded-md border border-border bg-muted/40 py-1 pr-1 pl-2 text-xs">
              <Paperclip className="size-3.5 shrink-0 text-muted-foreground" />
              <span className="truncate">{file.name}</span>
              <span className="shrink-0 text-muted-foreground">{formatSize(file.size)}</span>
              <Button type="button" variant="ghost" size="icon-sm" className="size-6" aria-label={`Remover ${file.name}`} onClick={() => onChange(files.filter((_, i) => i !== index))}>
                <X />
              </Button>
            </li>
          ))}
        </ul>
      )}
      <Button type="button" variant="outline" size="sm" disabled={disabled || files.length >= MAX_FILES} onClick={() => input.current?.click()}>
        <Paperclip /> Anexar
      </Button>
      <p className="text-xs text-muted-foreground">Até {MAX_FILES} imagens ou PDF, 10 MB no total.</p>
    </div>
  );
}

function NewTicketDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [subject, setSubject] = useState('');
  const [category, setCategory] = useState<TicketCategory>('question');
  const [body, setBody] = useState('');
  const [files, setFiles] = useState<File[]>([]);
  const problem = filesProblem(files);
  const send = useMutation({
    mutationFn: () => api.post<SupportTicketDetail>('/support/tickets', messageForm({ subject: subject.trim(), category, body: body.trim() }, files)),
    onSuccess: (ticket) => {
      queryClient.invalidateQueries({ queryKey: [LIST_KEY] });
      toast.success(`Chamado #${ticket.number} aberto. Avisaremos por e-mail quando respondermos.`);
      onOpenChange(false);
      setSubject('');
      setBody('');
      setFiles([]);
      navigate(`/support/${ticket.id}`);
    },
  });
  const ready = subject.trim() !== '' && body.trim() !== '' && !problem && !send.isPending;
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-xl">
        <DialogHeader>
          <DialogTitle>Novo chamado</DialogTitle>
          <DialogDescription>Conte o que aconteceu: a equipe de suporte responde por aqui e avisa por e-mail.</DialogDescription>
        </DialogHeader>
        <form
          id="new-ticket"
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            if (ready) send.mutate();
          }}
        >
          {(send.error || problem) && <FormAlert message={problem ?? errorMessage(send.error)} />}
          <div className="grid gap-4 sm:grid-cols-[1fr_11rem]">
            <div className="space-y-2">
              <Label htmlFor="ticket-subject">Assunto</Label>
              <Input id="ticket-subject" value={subject} maxLength={200} autoFocus onChange={(event) => setSubject(event.target.value)} />
            </div>
            <div className="space-y-2">
              <Label>Categoria</Label>
              <Select value={category} onValueChange={(value) => setCategory(value as TicketCategory)}>
                <SelectTrigger aria-label="Categoria">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {TICKET_CATEGORIES.map((item) => (
                    <SelectItem key={item.value} value={item.value}>
                      {item.label}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          </div>
          <div className="space-y-2">
            <Label htmlFor="ticket-body">Mensagem</Label>
            <Textarea id="ticket-body" rows={6} maxLength={10000} value={body} placeholder="O que você estava fazendo, o que esperava e o que aconteceu." onChange={(event) => setBody(event.target.value)} />
          </div>
          <FilePicker files={files} onChange={setFiles} disabled={send.isPending} />
        </form>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Cancelar
          </Button>
          <Button type="submit" form="new-ticket" disabled={!ready}>
            {send.isPending ? <LoaderCircle className="animate-spin" /> : <Send />} Abrir chamado
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

/** The files of a message: images as thumbnails, the others as links. */
export function MessageFiles({ message }: { message: SupportMessage }) {
  if (message.attachments.length === 0) return null;
  return (
    <ul className="mt-3 flex flex-wrap gap-2">
      {message.attachments.map((file) => (
        <li key={file.id}>
          <a href={file.url} target="_blank" rel="noreferrer" className="group block" title={file.fileName}>
            {file.contentType.startsWith('image/') ? (
              <img src={file.url} alt={file.fileName} className="h-24 w-32 rounded-md border border-border object-cover transition group-hover:opacity-90" />
            ) : (
              <span className="flex h-10 max-w-56 items-center gap-2 rounded-md border border-border bg-background px-2.5 text-xs group-hover:bg-muted">
                <FileText className="size-4 shrink-0 text-muted-foreground" />
                <span className="truncate">{file.fileName}</span>
                <span className="shrink-0 text-muted-foreground">{formatSize(file.size)}</span>
              </span>
            )}
          </a>
        </li>
      ))}
    </ul>
  );
}

/** The conversation: the messages of the company's side on the right, the support's on the left. */
function Thread({ messages, mine }: { messages: SupportMessage[]; mine: (message: SupportMessage) => boolean }) {
  return (
    <ol className="space-y-4">
      {messages.map((message) => {
        const right = mine(message);
        return (
          <li key={message.id} className={cn('flex gap-3', right && 'flex-row-reverse')}>
            <div className={cn('flex size-9 shrink-0 items-center justify-center rounded-full text-xs font-semibold', right ? 'bg-primary/10 text-primary' : 'bg-emerald-500/10 text-emerald-700 dark:text-emerald-400')}>
              {right ? message.authorName.trim().charAt(0).toUpperCase() || '?' : <Headset className="size-4" />}
            </div>
            <div className={cn('max-w-[min(42rem,85%)] rounded-xl border px-4 py-3', right ? 'border-primary/20 bg-primary/5' : 'border-border bg-card')}>
              <div className={cn('mb-1 flex flex-wrap items-baseline gap-x-2 text-xs text-muted-foreground', right && 'justify-end')}>
                <span className="font-medium text-foreground">{right ? message.authorName : `${message.authorName} · Suporte`}</span>
                <time dateTime={message.createdAt}>{formatDateTime(message.createdAt)}</time>
              </div>
              <p className="text-sm leading-relaxed break-words whitespace-pre-wrap">{message.body}</p>
              <MessageFiles message={message} />
            </div>
          </li>
        );
      })}
    </ol>
  );
}

export function SupportTicketPage() {
  const { id } = useParams();
  const { company } = useAuth();
  const queryClient = useQueryClient();
  const key = [LIST_KEY, company?.id, id];
  const ticket = useQuery({ queryKey: key, queryFn: () => api.get<SupportTicketDetail>(`/support/tickets/${id}`) });
  const [body, setBody] = useState('');
  const [files, setFiles] = useState<File[]>([]);
  const [opening, setOpening] = useState(false);
  const problem = filesProblem(files);
  const send = useMutation({
    mutationFn: () => api.post<SupportTicketDetail>(`/support/tickets/${id}/messages`, messageForm({ body: body.trim() }, files)),
    onSuccess: (saved) => {
      queryClient.setQueryData(key, saved);
      queryClient.invalidateQueries({ queryKey: [LIST_KEY] });
      setBody('');
      setFiles([]);
      toast.success('Resposta enviada.');
    },
  });

  if (ticket.isPending) {
    return (
      <div className="space-y-4">
        <Skeleton className="h-9 w-80" />
        <Skeleton className="h-28 w-full" />
        <Skeleton className="h-28 w-full" />
      </div>
    );
  }
  if (ticket.error || !ticket.data) {
    return <FormAlert message={errorMessage(ticket.error, 'Chamado não encontrado.')} />;
  }
  const t = ticket.data;
  const open = canReply(t);
  return (
    <div className="mx-auto max-w-4xl">
      <PageToolbar
        title={`#${t.number} · ${t.subject}`}
        description={
          <span className="flex flex-wrap items-center gap-2">
            <StatusBadge status={t.status} label={TICKET_STATUS[t.status]} />
            <Badge variant="secondary">{CATEGORY_LABEL[t.category]}</Badge>
            <span>
              Aberto em {formatDate(t.createdAt)}
              {t.openedBy === 'operator' ? ' pela equipe de suporte' : t.user ? ` por ${t.user.name}` : ''}
            </span>
          </span>
        }
        actions={
          <Button variant="outline" asChild>
            <Link to="/support">
              <ArrowLeft /> Chamados
            </Link>
          </Button>
        }
      />
      <Thread messages={t.messages} mine={(message) => message.author === 'user'} />
      <div className="mt-6">
        {open ? (
          <Card>
            <CardContent className="space-y-3 pt-5">
              {t.status === 'closed' && t.reopenUntil && (
                <Alert>
                  <LifeBuoy />
                  <AlertTitle>Este chamado foi encerrado</AlertTitle>
                  <AlertDescription>Se ainda precisar de ajuda, responda até {formatDate(t.reopenUntil)} e ele será reaberto.</AlertDescription>
                </Alert>
              )}
              {(send.error || problem) && <FormAlert message={problem ?? errorMessage(send.error)} />}
              <Label htmlFor="reply-body" className="sr-only">
                Resposta
              </Label>
              <Textarea id="reply-body" rows={4} maxLength={10000} value={body} placeholder="Escreva a sua resposta" onChange={(event) => setBody(event.target.value)} />
              <div className="flex flex-wrap items-start justify-between gap-3">
                <FilePicker files={files} onChange={setFiles} disabled={send.isPending} />
                <Button disabled={body.trim() === '' || !!problem || send.isPending} onClick={() => send.mutate()}>
                  {send.isPending ? <LoaderCircle className="animate-spin" /> : <Send />} {t.status === 'closed' ? 'Reabrir e enviar' : 'Enviar'}
                </Button>
              </div>
            </CardContent>
          </Card>
        ) : (
          <Alert>
            <LifeBuoy />
            <AlertTitle>Chamado encerrado em {formatDate(t.closedAt)}</AlertTitle>
            <AlertDescription>
              <p>Para continuar, abra um novo chamado.</p>
              <Button size="sm" className="mt-2" onClick={() => setOpening(true)}>
                <Plus /> Novo chamado
              </Button>
            </AlertDescription>
          </Alert>
        )}
      </div>
      <NewTicketDialog open={opening} onOpenChange={setOpening} />
    </div>
  );
}
