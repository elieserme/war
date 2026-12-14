/**
 * The actions of a service order that need data (04 §11.4), shared by the board and the
 * detail: the approval of the quote, the completion (diagnosis, solution, warranty), the
 * delivery (payment now or a payment term, the signature of the customer) and the technician.
 */
import { ReactNode, useEffect, useRef, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Eraser, LoaderCircle } from '@/components/icons';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { invalidateAfter } from '@/api/invalidate';
import { APPROVAL_CHANNELS, type DeliverBody, type ServiceOrder } from '@/api/service-orders';
import { usePaymentTerms } from '@/api/sales';
import { formatMoney, toNumber } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Textarea } from '@/components/ui/textarea';
import { useUserNames } from '@/components/erp/audit-timeline';
import { FormAlert } from '@/components/erp/form-alert';
import { PaymentDialog } from '@/pages/sales/payment-dialog';

/** POST /service-orders/{id}/{action}; the lists, the board and the order are refreshed. */
export function useServiceOrderAction<B>(id: string | null, action: string, success: string, onDone?: (order: ServiceOrder) => void) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: B) => api.post<ServiceOrder>(`/service-orders/${id}/${action}`, body),
    onSuccess: (order) => {
      invalidateAfter(queryClient, 'serviceOrder');
      toast.success(success);
      onDone?.(order);
    },
  });
}

function ActionDialog({
  open,
  onOpenChange,
  title,
  description,
  pending,
  error,
  confirmLabel,
  disabled,
  onConfirm,
  children,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  description?: ReactNode;
  pending: boolean;
  error: unknown;
  confirmLabel: string;
  disabled?: boolean;
  onConfirm: () => void;
  children: ReactNode;
}) {
  return (
    <Dialog open={open} onOpenChange={(value) => !pending && onOpenChange(value)}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          {description && <DialogDescription>{description}</DialogDescription>}
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(event) => {
            event.preventDefault();
            onConfirm();
          }}
        >
          <div className="space-y-4">
            {children}
            {error ? <FormAlert message={errorMessage(error)} /> : null}
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)} disabled={pending}>
              Voltar
            </Button>
            <Button type="submit" disabled={pending || disabled}>
              {pending && <LoaderCircle className="animate-spin" />}
              {confirmLabel}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

interface DialogProps {
  order: { id: string; code: string; total?: string; customerName?: string | null } | null;
  onOpenChange: (open: boolean) => void;
  onDone?: (order: ServiceOrder) => void;
}

/** The answer of the customer to the quote: approved goes on, refused stays waiting. */
export function ApprovalDialog({ order, onOpenChange, onDone }: DialogProps) {
  const [approved, setApproved] = useState('yes');
  const [name, setName] = useState('');
  const [channel, setChannel] = useState('presencial');
  const mutation = useServiceOrderAction<{ approved: boolean; approvedByName: string | null; channel: string }>(
    order?.id ?? null,
    'approval',
    approved === 'yes' ? 'Orçamento aprovado.' : 'Recusa registrada.',
    (next) => {
      onOpenChange(false);
      onDone?.(next);
    },
  );
  useEffect(() => {
    if (order) {
      setApproved('yes');
      setName(order.customerName ?? '');
      mutation.reset();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [order]);

  return (
    <ActionDialog
      open={!!order}
      onOpenChange={onOpenChange}
      title={`Resposta do orçamento ${order?.code ?? ''}`}
      description={order?.total ? `Total do orçamento: ${formatMoney(order.total)}` : undefined}
      pending={mutation.isPending}
      error={mutation.error}
      confirmLabel="Registrar"
      onConfirm={() => mutation.mutate({ approved: approved === 'yes', approvedByName: name.trim() || null, channel })}
    >
      <RadioGroup value={approved} onValueChange={setApproved} className="flex gap-6">
        <label className="flex items-center gap-2 text-sm">
          <RadioGroupItem value="yes" /> Aprovado
        </label>
        <label className="flex items-center gap-2 text-sm">
          <RadioGroupItem value="no" /> Recusado
        </label>
      </RadioGroup>
      <div className="grid gap-4 sm:grid-cols-2">
        <div className="space-y-2">
          <Label htmlFor="approved-by">Quem respondeu</Label>
          <Input id="approved-by" value={name} onChange={(event) => setName(event.target.value)} />
        </div>
        <div className="space-y-2">
          <Label>Canal</Label>
          <Select value={channel} onValueChange={setChannel}>
            <SelectTrigger aria-label="Canal">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {APPROVAL_CHANNELS.map((item) => (
                <SelectItem key={item.value} value={item.value}>
                  {item.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
      </div>
      {approved === 'no' && <p className="text-sm text-muted-foreground">A OS fica aguardando; conclua-a com o que foi feito (por exemplo, a taxa de diagnóstico).</p>}
    </ActionDialog>
  );
}

/** The end of the work: the diagnosis or the solution, and the days of warranty. */
export function CompleteDialog({ order, onOpenChange, onDone, defaults }: DialogProps & { defaults?: Pick<ServiceOrder, 'diagnosis' | 'solution' | 'warrantyDays'> }) {
  const [diagnosis, setDiagnosis] = useState('');
  const [solution, setSolution] = useState('');
  const [warranty, setWarranty] = useState('90');
  const mutation = useServiceOrderAction<{ diagnosis: string | null; solution: string | null; warrantyDays: number | null }>(order?.id ?? null, 'complete', 'OS concluída.', (next) => {
    onOpenChange(false);
    onDone?.(next);
  });
  useEffect(() => {
    if (order) {
      setDiagnosis(defaults?.diagnosis ?? '');
      setSolution(defaults?.solution ?? '');
      setWarranty(String(defaults?.warrantyDays ?? 90));
      mutation.reset();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [order]);

  return (
    <ActionDialog
      open={!!order}
      onOpenChange={onOpenChange}
      title={`Concluir ${order?.code ?? ''}`}
      description="As peças saem do estoque e a garantia começa hoje."
      pending={mutation.isPending}
      error={mutation.error}
      confirmLabel="Concluir"
      disabled={!diagnosis.trim() && !solution.trim()}
      onConfirm={() => mutation.mutate({ diagnosis: diagnosis.trim() || null, solution: solution.trim() || null, warrantyDays: warranty === '' ? null : Number(warranty) })}
    >
      <div className="space-y-2">
        <Label htmlFor="complete-diagnosis">Diagnóstico</Label>
        <Textarea id="complete-diagnosis" rows={3} value={diagnosis} onChange={(event) => setDiagnosis(event.target.value)} />
      </div>
      <div className="space-y-2">
        <Label htmlFor="complete-solution">Solução</Label>
        <Textarea id="complete-solution" rows={3} value={solution} onChange={(event) => setSolution(event.target.value)} />
      </div>
      <div className="w-40 space-y-2">
        <Label htmlFor="complete-warranty">Garantia (dias)</Label>
        <Input id="complete-warranty" type="number" min={0} max={3650} value={warranty} onChange={(event) => setWarranty(event.target.value)} />
      </div>
    </ActionDialog>
  );
}

/** The technician of the order (POST /assign). */
export function AssignDialog({ order, onOpenChange, onDone, current }: DialogProps & { current?: string | null }) {
  const users = useUserNames();
  const [technician, setTechnician] = useState('');
  const mutation = useServiceOrderAction<{ technicianId: string }>(order?.id ?? null, 'assign', 'Técnico atribuído.', (next) => {
    onOpenChange(false);
    onDone?.(next);
  });
  useEffect(() => {
    if (order) {
      setTechnician(current ?? '');
      mutation.reset();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [order]);
  return (
    <ActionDialog
      open={!!order}
      onOpenChange={onOpenChange}
      title={`Técnico da ${order?.code ?? ''}`}
      pending={mutation.isPending}
      error={mutation.error}
      confirmLabel="Atribuir"
      disabled={!technician}
      onConfirm={() => mutation.mutate({ technicianId: technician })}
    >
      <Select value={technician} onValueChange={setTechnician}>
        <SelectTrigger aria-label="Técnico">
          <SelectValue placeholder="Escolha o técnico" />
        </SelectTrigger>
        <SelectContent>
          {[...users.entries()].map(([id, name]) => (
            <SelectItem key={id} value={id}>
              {name}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    </ActionDialog>
  );
}

/** A pad for the signature, as a PNG data URL (null while empty). */
export function SignaturePad({ onChange, label = 'Assinatura do cliente' }: { onChange: (dataUrl: string | null) => void; label?: string }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const drawing = useRef(false);
  const [empty, setEmpty] = useState(true);

  const point = (event: React.PointerEvent<HTMLCanvasElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    return { x: ((event.clientX - rect.left) * event.currentTarget.width) / rect.width, y: ((event.clientY - rect.top) * event.currentTarget.height) / rect.height };
  };
  const clear = () => {
    const context = canvas.current?.getContext('2d');
    context?.clearRect(0, 0, canvas.current!.width, canvas.current!.height);
    setEmpty(true);
    onChange(null);
  };

  return (
    <div className="space-y-2">
      <div className="flex items-center justify-between">
        <Label>{label}</Label>
        {!empty && (
          <Button type="button" variant="ghost" size="sm" onClick={clear}>
            <Eraser /> Limpar
          </Button>
        )}
      </div>
      <canvas
        ref={canvas}
        width={600}
        height={180}
        aria-label={label}
        className="h-36 w-full touch-none rounded-md border border-dashed border-input bg-white"
        onPointerDown={(event) => {
          drawing.current = true;
          event.currentTarget.setPointerCapture(event.pointerId);
          const context = event.currentTarget.getContext('2d')!;
          const { x, y } = point(event);
          context.lineWidth = 2.5;
          context.lineCap = 'round';
          context.strokeStyle = '#111';
          context.beginPath();
          context.moveTo(x, y);
        }}
        onPointerMove={(event) => {
          if (!drawing.current) return;
          const context = event.currentTarget.getContext('2d')!;
          const { x, y } = point(event);
          context.lineTo(x, y);
          context.stroke();
          if (empty) setEmpty(false);
        }}
        onPointerUp={(event) => {
          drawing.current = false;
          if (!empty) onChange(event.currentTarget.toDataURL('image/png'));
        }}
      />
    </div>
  );
}

/**
 * The delivery of a completed order: paid now (the payment dialog of the sales), or billed by
 * a payment term (receivables), with the signature of the customer.
 */
export function DeliverDialog({ order, onOpenChange, onDone }: { order: ServiceOrder | null; onOpenChange: (open: boolean) => void; onDone?: (order: ServiceOrder) => void }) {
  const terms = usePaymentTerms();
  const [mode, setMode] = useState<'now' | 'term'>('now');
  const [term, setTerm] = useState('');
  const [signature, setSignature] = useState<string | null>(null);
  const [paying, setPaying] = useState(false);
  const mutation = useServiceOrderAction<DeliverBody>(order?.id ?? null, 'deliver', 'OS entregue.', (next) => {
    setPaying(false);
    onOpenChange(false);
    onDone?.(next);
  });
  useEffect(() => {
    if (order) {
      setMode('now');
      setTerm(order.paymentTermId ?? '');
      setSignature(null);
      mutation.reset();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [order]);

  const total = order ? toNumber(order.total) : 0;
  const free = total <= 0;
  const confirm = () => {
    if (free) mutation.mutate({ signature });
    else if (mode === 'term') mutation.mutate({ paymentTermId: term, signature });
    else setPaying(true);
  };

  return (
    <>
      <ActionDialog
        open={!!order && !paying}
        onOpenChange={onOpenChange}
        title={`Entregar ${order?.code ?? ''}`}
        description={free ? 'Sem valor a cobrar.' : `Total a receber: ${formatMoney(order?.total)}`}
        pending={mutation.isPending}
        error={paying ? null : mutation.error}
        confirmLabel={free || mode === 'term' ? 'Entregar' : 'Receber e entregar'}
        disabled={!free && mode === 'term' && !term}
        onConfirm={confirm}
      >
        {!free && (
          <RadioGroup value={mode} onValueChange={(value) => setMode(value as 'now' | 'term')} className="space-y-2">
            <label className="flex items-center gap-2 text-sm">
              <RadioGroupItem value="now" /> Receber agora
            </label>
            <label className="flex items-center gap-2 text-sm">
              <RadioGroupItem value="term" /> Faturar a prazo (contas a receber)
            </label>
          </RadioGroup>
        )}
        {!free && mode === 'term' && (
          <Select value={term} onValueChange={setTerm}>
            <SelectTrigger aria-label="Condição de pagamento">
              <SelectValue placeholder="Condição de pagamento" />
            </SelectTrigger>
            <SelectContent>
              {(terms.data ?? []).map((item) => (
                <SelectItem key={item.id} value={item.id}>
                  {item.name}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        )}
        <SignaturePad onChange={setSignature} />
      </ActionDialog>
      <PaymentDialog
        open={paying}
        onOpenChange={setPaying}
        total={Math.round(total * 100)}
        hasCustomer
        pending={mutation.isPending}
        error={mutation.error ? errorMessage(mutation.error) : null}
        onConfirm={(payments) => mutation.mutate({ payments, signature })}
      />
    </>
  );
}
