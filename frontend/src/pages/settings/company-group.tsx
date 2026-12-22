import { useState, type FormEvent } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { formatCnpj, isValidCnpj, normalizeCnpj } from '@/shared/documents';
import { TAX_REGIME } from '@/shared/labels';
import { maskCnpj } from '@/shared/masks';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { FormAlert } from '@/components/erp/form-alert';
import { Building2 } from '@/components/icons';

type Group = {
  canCreate: boolean;
  companies: {
    id: string;
    tradeName: string;
    legalName: string;
    billing: boolean;
  }[];
};

export function CompanyGroup({ id, dirty }: { id: string; dirty: boolean }) {
  const { user, switchCompany, reload } = useAuth();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [cnpj, setCnpj] = useState('');
  const [error, setError] = useState<string | null>(null);
  const group = useQuery({
    queryKey: ['company-group', user?.id, id],
    queryFn: () => api.get<Group>('/companies'),
    retry: false,
  });
  const enter = useMutation({
    mutationFn: (target: string) => switchCompany(target),
    onSuccess: () => navigate('/', { replace: true }),
    onError: (e) => toast.error(errorMessage(e)),
  });
  const add = useMutation({
    mutationFn: (body: Record<string, string>) => api.post('/companies', body),
    onError: (e) => setError(errorMessage(e)),
    onSuccess: async () => {
      setOpen(false);
      toast.success('Empresa cadastrada. A empresa ativa continua a mesma.');
      const results = await Promise.allSettled([
        reload(),
        group.refetch({ throwOnError: true }),
      ]);
      if (results.some((result) => result.status === 'rejected'))
        toast.error(
          'Cadastro salvo. Atualize a página para recarregar os vínculos.',
        );
    },
  });

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (add.isPending) return;
    const data = new FormData(event.currentTarget);
    const legalName = String(data.get('legalName') ?? '').trim();
    const tradeName = String(data.get('tradeName') ?? '').trim();
    if (!isValidCnpj(normalizeCnpj(cnpj))) return setError('Informe um CNPJ válido.');
    if (!legalName || !tradeName)
      return setError('Preencha a razão social e o nome fantasia.');
    setError(null);
    add.mutate({
      cnpj: normalizeCnpj(cnpj),
      legalName,
      tradeName,
      taxRegime: String(data.get('taxRegime')),
    });
  }

  if (group.error instanceof ApiError && group.error.status === 404)
    return null;
  if (group.isError) return <FormAlert message={errorMessage(group.error)} />;
  if (!group.data) return null;
  return (
    <Card className="mb-6">
      <CardContent className="p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="flex items-center gap-2 font-semibold">
            <Building2 className="size-5 text-primary" />
            Empresas da assinatura
          </h2>
          {group.data.canCreate && (
            <Button
              type="button"
              disabled={enter.isPending || add.isPending}
              onClick={() => {
                setCnpj('');
                setError(null);
                setOpen(true);
              }}
            >
              Nova empresa
            </Button>
          )}
        </div>
        <ul className="mt-3 divide-y">
          {group.data.companies.map((item) => (
            <li
              key={item.id}
              className="flex items-center justify-between gap-3 py-3"
            >
              <div className="min-w-0">
                <p className="break-words text-sm font-medium">
                  {item.tradeName}{' '}
                  {item.billing && (
                    <span className="ml-1 rounded bg-muted px-2 py-1 text-xs">
                      Titular
                    </span>
                  )}
                </p>
                <p className="mt-1 break-words text-sm text-muted-foreground">
                  {formatCnpj(item.id)} · {item.legalName}
                </p>
              </div>
              {item.id === id ? (
                <span className="text-sm font-semibold text-primary">
                  Atual
                </span>
              ) : (
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  disabled={dirty || enter.isPending || add.isPending}
                  onClick={() => enter.mutate(item.id)}
                  aria-label={`Entrar em ${item.tradeName}`}
                >
                  Entrar
                </Button>
              )}
            </li>
          ))}
        </ul>
        <p className="text-sm text-muted-foreground">
          {dirty
            ? 'Salve as alterações antes de trocar de empresa.'
            : 'Os dados abaixo pertencem à empresa atual.'}
        </p>
        <Dialog
          open={open}
          onOpenChange={(next) => {
            if (!add.isPending) setOpen(next);
          }}
        >
          <DialogContent className="max-h-[90dvh] overflow-auto">
            <DialogHeader>
              <DialogTitle>Nova empresa</DialogTitle>
              <DialogDescription>
                A loja inicial usará uma vaga da assinatura. O estoque, os
                cadastros e os documentos serão independentes.
              </DialogDescription>
            </DialogHeader>
            <form className="space-y-4" onSubmit={save}>
              {error && <FormAlert message={error} />}
              <div className="space-y-2">
                <Label htmlFor="new-company-cnpj">CNPJ</Label>
                <Input
                  required
                  autoFocus
                  id="new-company-cnpj"
                  placeholder="00.000.000/0000-00"
                  value={cnpj}
                  onChange={(e) => setCnpj(maskCnpj(e.target.value))}
                />
              </div>
              <div className="space-y-2">
                <Label htmlFor="new-company-legal">Razão social</Label>
                <Input
                  required
                  name="legalName"
                  id="new-company-legal"
                  maxLength={255}
                />
              </div>
              <div className="space-y-2">
                <Label htmlFor="new-company-name">Nome fantasia</Label>
                <Input
                  required
                  name="tradeName"
                  id="new-company-name"
                  maxLength={255}
                />
              </div>
              <div className="space-y-2">
                <Label htmlFor="new-company-tax">Regime tributário</Label>
                <select
                  className="h-10 w-full rounded-md border bg-background px-3 text-sm"
                  name="taxRegime"
                  id="new-company-tax"
                  defaultValue="simples_nacional"
                >
                  {Object.entries(TAX_REGIME).map(([value, label]) => (
                    <option key={value} value={value}>
                      {label}
                    </option>
                  ))}
                </select>
              </div>
              <DialogFooter>
                <Button
                  type="button"
                  variant="outline"
                  disabled={add.isPending}
                  onClick={() => setOpen(false)}
                >
                  Cancelar
                </Button>
                <Button type="submit" disabled={add.isPending}>
                  {add.isPending ? 'Salvando…' : 'Cadastrar empresa'}
                </Button>
              </DialogFooter>
            </form>
          </DialogContent>
        </Dialog>
      </CardContent>
    </Card>
  );
}
