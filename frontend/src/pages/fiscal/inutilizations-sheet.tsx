/**
 * The inutilizações of numbering of the NF-e and of the NFC-e (11 §11.4, §14): the list, newest
 * first, and the form that inutilizes numbers the numbering passed and no nota used (a rejected
 * one, a gap), at the SEFAZ. The ones made by themselves (the number of an NFC-e a PDV printed
 * off-line and discarded, 11 §14.6) are marked "Automática".
 */
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Ban, FileCode, FileText, LoaderCircle } from '@/components/icons';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { discardedBy, EVENT_STATUS_LABEL, EVENT_STATUS_VARIANT, type FiscalEvent, inutilizationBody, type InutilizationValues } from '@/api/fiscal';
import { useAuth } from '@/auth/auth-context';
import { formatDateTime } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '@/components/ui/sheet';
import { Textarea } from '@/components/ui/textarea';
import { ResubmitFiscalEvent } from './resubmit-fiscal-event';
import { FormAlert } from '@/components/erp/form-alert';
import { download } from './fiscal-document-card';

const EMPTY: InutilizationValues = { model: 'nfe', series: '', start: '', end: '', reason: '' };

export function InutilizationsSheet({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const { can, company } = useAuth();
  const queryClient = useQueryClient();
  const [values, setValues] = useState<InutilizationValues>(EMPTY);
  const [error, setError] = useState<string | null>(null);
  const key = ['fiscal-inutilizations', company?.id];
  const list = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => api.get<FiscalEvent[]>('/fiscal/inutilizations', { size: 50 }, { signal }),
    enabled: open,
    refetchInterval: (query) => (query.state.data?.some((item) => item.status === 'pending') ? 5000 : false),
  });
  const send = useMutation({
    mutationFn: (body: NonNullable<ReturnType<typeof inutilizationBody>['body']>) => api.post<FiscalEvent>('/fiscal/inutilizations', body),
    onSuccess: (event) => {
      setValues((v) => ({ ...EMPTY, model: v.model }));
      setError(null);
      toast.success(event.status === 'registered' ? 'Numeração inutilizada.' : 'Inutilização enviada à SEFAZ.');
    },
    onError: (e) => setError(errorMessage(e)),
    onSettled: () => queryClient.invalidateQueries({ queryKey: key }),
  });
  const field = (name: Exclude<keyof InutilizationValues, 'model'>) => (event: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) =>
    setValues((v) => ({ ...v, [name]: name === 'reason' ? event.target.value : event.target.value.replace(/\D/g, '') }));
  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    const { body, problem } = inutilizationBody(values);
    if (!body) {
      setError(problem ?? null);
      return;
    }
    send.mutate(body);
  };

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent className="w-full overflow-y-auto sm:w-[460px] sm:max-w-none">
        <SheetHeader className="border-b">
          <SheetTitle>Inutilização de numeração</SheetTitle>
          <SheetDescription>Números de NF-e ou NFC-e que a numeração pulou ou que ficaram com uma nota rejeitada, inutilizados na SEFAZ.</SheetDescription>
        </SheetHeader>
        <div className="space-y-6 p-4 text-sm">
          {can('fiscal.manage') && (
            <form className="space-y-3" onSubmit={submit}>
              {error && <FormAlert message={error} onClose={() => setError(null)} />}
              <div className="space-y-1.5">
                <Label htmlFor="inutilization-model">Numeração</Label>
                <Select value={values.model} onValueChange={(model) => setValues((v) => ({ ...v, model: model as InutilizationValues['model'] }))}>
                  <SelectTrigger id="inutilization-model">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="nfe">NF-e (modelo 55)</SelectItem>
                    <SelectItem value="nfce">NFC-e (modelo 65)</SelectItem>
                  </SelectContent>
                </Select>
              </div>
              <div className="grid grid-cols-3 gap-3">
                <div className="space-y-1.5">
                  <Label htmlFor="inutilization-series">Série</Label>
                  <Input id="inutilization-series" inputMode="numeric" placeholder="Padrão" value={values.series} onChange={field('series')} />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="inutilization-start">Do número</Label>
                  <Input id="inutilization-start" inputMode="numeric" value={values.start} onChange={field('start')} />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="inutilization-end">Ao número</Label>
                  <Input id="inutilization-end" inputMode="numeric" value={values.end} onChange={field('end')} />
                </div>
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="inutilization-reason">Motivo (15 a 255 caracteres)</Label>
                <Textarea id="inutilization-reason" maxLength={255} value={values.reason} onChange={field('reason')} />
              </div>
              <p className="text-xs text-muted-foreground">
                Só números já passados pela numeração, sem nota autorizada, cancelada ou em processamento; até 1000 de uma vez. A inutilização não pode
                ser desfeita e o número não volta a ser usado.
              </p>
              <Button type="submit" size="sm" disabled={send.isPending}>
                {send.isPending ? <LoaderCircle className="animate-spin" /> : <Ban />} Inutilizar
              </Button>
            </form>
          )}
          <div className="space-y-2">
            <p className="font-medium text-foreground">Inutilizações</p>
            {list.isError && <FormAlert message={errorMessage(list.error)} />}
            {list.data?.length === 0 && <p className="text-muted-foreground">Nenhuma numeração inutilizada.</p>}
            <ul className="space-y-2">
              {(list.data ?? []).map((item) => (
                <li key={item.id} className="space-y-1 rounded-md border border-border p-3">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-medium text-foreground">
                      {item.model === 'nfce' ? 'NFC-e' : 'NF-e'} série {item.series}: {item.start === item.end ? `nº ${item.start}` : `nº ${item.start} a ${item.end}`}
                    </span>
                    <Badge variant={EVENT_STATUS_VARIANT[item.status]}>
                      {item.status === 'pending' && <LoaderCircle className="animate-spin" />}
                      {EVENT_STATUS_LABEL[item.status]}
                    </Badge>
                    {discardedBy(item) && <Badge variant="secondary">Automática</Badge>}
                    <span className="ms-auto text-xs text-muted-foreground">{formatDateTime(item.createdAt)}</span>
                  </div>
                  <p className="text-muted-foreground">{item.text}</p>
                  {item.environment === 'homologacao' && <p className="text-xs text-muted-foreground">Em homologação: sem valor fiscal.</p>}
                  {item.status !== 'registered' &&
                    item.messages.map((message, index) => (
                      <p key={index} className="text-xs text-destructive">
                        {message.code} {message.description}
                      </p>
                    ))}
                  <ResubmitFiscalEvent event={item} queryKey={key} />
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
        </div>
      </SheetContent>
    </Sheet>
  );
}
