/**
 * The profile of a customer/supplier (/registry/partners/:id, 06 §5): the summary (sold,
 * purchased, open bills, service orders), the data, addresses, contacts and the history.
 */
import { ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Building2, Mail, MapPin, MessageCircle, Pencil, Phone, Star, Trash2, UserRound } from 'lucide-react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { formatCep, formatDate, formatMoney, formatPhone, toNumber } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { AuditTimeline } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { ADDRESS_KINDS, formatDocument, IE_INDICATORS, label, Partner, PARTNER_FIELDS, PartnerSummary } from './partner-model';

function Figure({ label: title, value, hint, tone }: { label: string; value: ReactNode; hint?: ReactNode; tone?: string }) {
  return (
    <div className="rounded-lg border border-border p-4">
      <div className="text-sm text-secondary-foreground">{title}</div>
      <div className={`mt-1 text-xl font-semibold ${tone ?? 'text-mono'}`}>{value}</div>
      {hint && <div className="mt-0.5 text-xs text-muted-foreground">{hint}</div>}
    </div>
  );
}

function Row({ label: title, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[160px_1fr] gap-3 py-2 text-sm">
      <dt className="text-secondary-foreground">{title}</dt>
      <dd className="min-w-0 break-words text-mono">{children || '—'}</dd>
    </div>
  );
}

export function PartnerPage() {
  const { id = '' } = useParams();
  const navigate = useNavigate();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const { can, company } = useAuth();

  const query = useQuery({
    queryKey: ['partners', company?.id, id],
    queryFn: ({ signal }) => api.get<Partner>(`/partners/${id}`, undefined, { signal }),
  });
  const summary = useQuery({
    queryKey: ['partners', company?.id, id, 'summary'],
    queryFn: ({ signal }) => api.get<PartnerSummary>(`/partners/${id}/summary`, undefined, { signal }),
  });
  const terms = useQuery({
    queryKey: ['payment-terms', company?.id, 'options'],
    queryFn: ({ signal }) => api.page<{ id: string; name: string }>('/payment-terms', { page: 0, size: 100, sort: 'name' }, signal),
    enabled: !!query.data?.defaultPaymentTermId,
  });

  const partner = query.data;

  const remove = () =>
    partner &&
    confirm({
      title: `Excluir ${partner.tradeName || partner.name}?`,
      description: 'O cadastro vai para a lixeira e pode ser restaurado. Vendas, compras e títulos já lançados não mudam.',
      confirmLabel: 'Excluir',
      destructive: true,
      action: () => api.delete(`/partners/${partner.id}`),
    }).then((done) => {
      if (!done) return;
      toast.success('Cadastro excluído.');
      queryClient.invalidateQueries({ queryKey: ['partners'] });
      navigate('/registry/partners');
    });

  if (query.isLoading) {
    return (
      <div className="container space-y-5 pb-5">
        <Skeleton className="h-12 w-1/2" />
        <Skeleton className="h-28 w-full" />
        <Skeleton className="h-80 w-full" />
      </div>
    );
  }
  if (!partner) {
    return (
      <div className="container pb-5">
        <PageToolbar title="Cadastro" />
        <FormAlert message="Cadastro não encontrado. Ele pode ter sido excluído." />
      </div>
    );
  }

  const s = summary.data;
  const term = terms.data?.rows.find((item) => item.id === partner.defaultPaymentTermId);
  const whatsapp = partner.whatsapp || partner.mobile;

  return (
    <div className="container space-y-5 pb-5">
      <PageToolbar
        title={partner.tradeName || partner.name}
        description={
          <span className="flex flex-wrap items-center gap-2">
            {formatDocument(partner.personType, partner.document)}
            {partner.isCustomer && (
              <Badge variant="primary" appearance="light" size="sm">
                Cliente
              </Badge>
            )}
            {partner.isSupplier && (
              <Badge variant="info" appearance="light" size="sm">
                Fornecedor
              </Badge>
            )}
            {!partner.active && (
              <Badge variant="secondary" appearance="light" size="sm">
                Inativo
              </Badge>
            )}
          </span>
        }
        actions={
          <>
            {can('partners.delete') && (
              <Button variant="outline" onClick={remove}>
                <Trash2 /> Excluir
              </Button>
            )}
            {can('partners.update') && (
              <Button asChild>
                <Link to={`/registry/partners/${partner.id}/edit`}>
                  <Pencil /> Editar
                </Link>
              </Button>
            )}
          </>
        }
      />

      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
        {partner.isCustomer && (
          <Figure
            label="Comprou da empresa"
            value={s ? formatMoney(s.totalSold) : '…'}
            hint={s && (s.salesCount ? `${s.salesCount} ${s.salesCount === 1 ? 'venda' : 'vendas'}, a última em ${formatDate(s.lastSaleAt)}` : 'Nenhuma venda')}
          />
        )}
        {partner.isCustomer && (
          <Figure
            label="A receber em aberto"
            value={s ? formatMoney(s.openReceivable) : '…'}
            tone={s && toNumber(s.overdueReceivable) > 0 ? 'text-red-600' : undefined}
            hint={s && toNumber(s.overdueReceivable) > 0 ? `${formatMoney(s.overdueReceivable)} vencido` : undefined}
          />
        )}
        {partner.isSupplier && <Figure label="Comprado do fornecedor" value={s ? formatMoney(s.totalPurchased) : '…'} hint={s && `${s.receiptsCount} recebimentos`} />}
        {partner.isSupplier && <Figure label="A pagar em aberto" value={s ? formatMoney(s.openPayable) : '…'} />}
        {partner.isCustomer && <Figure label="OS em aberto" value={s ? s.openServiceOrders : '…'} />}
      </div>

      <Tabs defaultValue="data">
        <TabsList variant="line" className="mb-5">
          <TabsTrigger value="data">Dados</TabsTrigger>
          <TabsTrigger value="addresses">Endereços ({partner.addresses.length})</TabsTrigger>
          <TabsTrigger value="contacts">Contatos ({partner.contacts.length})</TabsTrigger>
          <TabsTrigger value="history">Histórico</TabsTrigger>
        </TabsList>

        <TabsContent value="data">
          <div className="grid gap-5 lg:grid-cols-2">
            <Card>
              <CardHeader>
                <CardTitle>Cadastro</CardTitle>
              </CardHeader>
              <CardContent>
                <dl className="divide-y divide-border">
                  <Row label={partner.personType === 'individual' ? 'Nome' : 'Razão social'}>{partner.name}</Row>
                  <Row label={partner.personType === 'individual' ? 'Apelido' : 'Nome fantasia'}>{partner.tradeName}</Row>
                  <Row label="Tipo">{partner.personType === 'individual' ? 'Pessoa física' : 'Pessoa jurídica'}</Row>
                  {partner.personType === 'individual' && <Row label="Nascimento">{partner.birthDate && formatDate(partner.birthDate)}</Row>}
                  <Row label="Código">{partner.code}</Row>
                  <Row label="Indicador de IE">{label(IE_INDICATORS, partner.ieIndicator)}</Row>
                  <Row label="Inscrição estadual">{partner.stateRegistration}</Row>
                  <Row label="Inscrição municipal">{partner.municipalRegistration}</Row>
                </dl>
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Contato e condições</CardTitle>
              </CardHeader>
              <CardContent>
                <dl className="divide-y divide-border">
                  <Row label="E-mail">
                    {partner.email && (
                      <a className="inline-flex items-center gap-1.5 text-primary hover:underline" href={`mailto:${partner.email}`}>
                        <Mail className="size-3.5" /> {partner.email}
                      </a>
                    )}
                  </Row>
                  <Row label="Telefone">
                    {partner.phone && (
                      <span className="inline-flex items-center gap-1.5">
                        <Phone className="size-3.5" /> {formatPhone(partner.phone)}
                      </span>
                    )}
                  </Row>
                  <Row label="Celular">{partner.mobile && formatPhone(partner.mobile)}</Row>
                  <Row label="WhatsApp">
                    {whatsapp && (
                      <a className="inline-flex items-center gap-1.5 text-primary hover:underline" href={`https://wa.me/55${whatsapp}`} target="_blank" rel="noreferrer">
                        <MessageCircle className="size-3.5" /> {formatPhone(whatsapp)}
                      </a>
                    )}
                  </Row>
                  <Row label="Limite de crédito">{formatMoney(partner.creditLimit)}</Row>
                  <Row label="Condição de pagamento">{term?.name}</Row>
                  <Row label="Etiquetas">
                    {partner.tags.length > 0 && (
                      <span className="flex flex-wrap gap-1">
                        {partner.tags.map((tag) => (
                          <Badge key={tag} variant="secondary" appearance="light" size="sm">
                            {tag}
                          </Badge>
                        ))}
                      </span>
                    )}
                  </Row>
                  <Row label="Observações">{partner.notes && <span className="whitespace-pre-line">{partner.notes}</span>}</Row>
                </dl>
              </CardContent>
            </Card>
          </div>
        </TabsContent>

        <TabsContent value="addresses">
          {partner.addresses.length === 0 ? (
            <p className="py-8 text-center text-sm text-muted-foreground">Nenhum endereço.</p>
          ) : (
            <div className="grid gap-4 md:grid-cols-2">
              {partner.addresses.map((address) => (
                <Card key={address.id}>
                  <CardContent className="flex gap-3 p-5">
                    <MapPin className="mt-0.5 size-5 shrink-0 text-muted-foreground" />
                    <div className="text-sm">
                      <div className="mb-1 flex items-center gap-2 font-medium text-mono">
                        {label(ADDRESS_KINDS, address.kind)}
                        {address.isDefault && (
                          <Badge variant="warning" appearance="light" size="sm">
                            <Star className="size-3" /> Padrão
                          </Badge>
                        )}
                      </div>
                      <div>
                        {address.street}
                        {address.number && `, ${address.number}`}
                        {address.complement && ` — ${address.complement}`}
                      </div>
                      <div className="text-secondary-foreground">
                        {[address.district, `${address.city}/${address.state}`, address.zipCode && formatCep(address.zipCode)].filter(Boolean).join(' · ')}
                      </div>
                    </div>
                  </CardContent>
                </Card>
              ))}
            </div>
          )}
        </TabsContent>

        <TabsContent value="contacts">
          {partner.contacts.length === 0 ? (
            <p className="py-8 text-center text-sm text-muted-foreground">Nenhum contato.</p>
          ) : (
            <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
              {partner.contacts.map((contact) => (
                <Card key={contact.id}>
                  <CardContent className="flex gap-3 p-5">
                    {partner.personType === 'company' ? <Building2 className="size-5 text-muted-foreground" /> : <UserRound className="size-5 text-muted-foreground" />}
                    <div className="min-w-0 text-sm">
                      <div className="font-medium text-mono">{contact.name}</div>
                      {contact.role && <div className="text-secondary-foreground">{contact.role}</div>}
                      {contact.email && <div className="truncate">{contact.email}</div>}
                      {contact.phone && <div>{formatPhone(contact.phone)}</div>}
                    </div>
                  </CardContent>
                </Card>
              ))}
            </div>
          )}
        </TabsContent>

        <TabsContent value="history">
          <Card>
            <CardContent className="p-5">
              {can('partners.audit') ? (
                <AuditTimeline resource="/partners" id={partner.id} labels={PARTNER_FIELDS} />
              ) : (
                <p className="py-6 text-center text-sm text-muted-foreground">Seu perfil não vê o histórico.</p>
              )}
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>
    </div>
  );
}
