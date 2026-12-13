/**
 * The manager's approval of a discount above the company's limit (04 §11.1): on the seller's
 * screen, a manager types their e-mail and password (POST /auth/verify-approval) and the sale
 * goes with the token of 5 minutes (approvalToken), which records them in approvedDiscountBy.
 */
import { type FormEvent, useEffect, useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { api, errorMessage } from '@/api/client';
import { LoaderCircle } from '@/components/icons';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { FormAlert } from '@/components/erp/form-alert';

export interface DiscountApproval {
  approvalToken: string;
  approvedBy: string;
  approverName: string;
  expiresAt: string;
}

/** Whether the approval still holds (a minute of margin before it expires). */
export const approvalValid = (approval: DiscountApproval | null, now = Date.now()) =>
  !!approval && new Date(approval.expiresAt).getTime() - 60_000 > now;

function ApprovalDialog({ open, onOpenChange, onApproved }: { open: boolean; onOpenChange: (open: boolean) => void; onApproved: (approval: DiscountApproval) => void }) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const verify = useMutation({
    mutationFn: () => api.post<DiscountApproval>('/auth/verify-approval', { email, password }),
    onSuccess: (approval) => {
      onApproved(approval);
      onOpenChange(false);
    },
  });
  useEffect(() => {
    if (open) {
      setEmail('');
      setPassword('');
      verify.reset();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (email.trim() && password) verify.mutate();
  };
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-sm">
        <form onSubmit={submit} noValidate>
          <DialogHeader>
            <DialogTitle>Aprovação do desconto</DialogTitle>
            <DialogDescription>Quem pode aprovar descontos digita o próprio e-mail e senha. A aprovação vale por 5 minutos.</DialogDescription>
          </DialogHeader>
          <div className="my-4 space-y-3">
            <FormAlert message={verify.error ? errorMessage(verify.error) : null} />
            <div className="space-y-2">
              <Label htmlFor="approver-email">E-mail do aprovador</Label>
              <Input id="approver-email" type="email" autoComplete="off" value={email} onChange={(event) => setEmail(event.target.value)} autoFocus />
            </div>
            <div className="space-y-2">
              <Label htmlFor="approver-password">Senha</Label>
              <Input id="approver-password" type="password" autoComplete="off" value={password} onChange={(event) => setPassword(event.target.value)} />
            </div>
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              Cancelar
            </Button>
            <Button type="submit" disabled={verify.isPending || !email.trim() || !password}>
              {verify.isPending && <LoaderCircle className="animate-spin" />} Aprovar
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

/**
 * The approval of a sale screen: the token while valid (send it as approvalToken), the button
 * that asks for one and the dialog. A new approval replaces the previous one.
 */
export function useDiscountApproval() {
  const [approval, setApproval] = useState<DiscountApproval | null>(null);
  const [open, setOpen] = useState(false);
  const [, tick] = useState(0);
  // Re-render when it expires, so the screen asks again
  useEffect(() => {
    if (!approval) return;
    const left = new Date(approval.expiresAt).getTime() - 60_000 - Date.now();
    const timer = window.setTimeout(() => tick((n) => n + 1), Math.max(left, 0) + 50);
    return () => window.clearTimeout(timer);
  }, [approval]);
  const valid = approvalValid(approval);
  return {
    token: valid ? approval!.approvalToken : undefined,
    approverName: valid ? approval!.approverName : null,
    ask: () => setOpen(true),
    clear: () => setApproval(null),
    dialog: <ApprovalDialog open={open} onOpenChange={setOpen} onApproved={setApproval} />,
  };
}

/** The notice of a discount above the limit, with the button that asks the approval. */
export function DiscountApprovalNotice({ limit, approverName, onAsk }: { limit: number; approverName: string | null; onAsk: () => void }) {
  if (approverName) {
    return <p className="text-sm text-muted-foreground">Desconto aprovado por {approverName}.</p>;
  }
  return (
    <div className="space-y-2">
      <FormAlert message={`Desconto acima de ${limit.toLocaleString('pt-BR')}% exige a aprovação de um gerente.`} />
      <Button type="button" variant="outline" size="sm" onClick={onAsk}>
        Pedir aprovação
      </Button>
    </div>
  );
}
