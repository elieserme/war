/**
 * The accounts of Google and Apple of the user (02 §5.7), in Minha conta > Segurança: which are
 * connected (GET /auth/social), connect one (POST /auth/social/link, with the ID token of the
 * provider; the way to connect an Apple account with the e-mail hidden) and disconnect it
 * (DELETE /auth/social/{provider}). The e-mail and password always work. When an owner or the
 * support turned the sign in with the providers off for the user, it says so and offers nothing.
 */
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LinkBreak, LinkSimple } from '@/components/icons';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import type { SocialStatus } from '@/api/types';
import { providerNames, SocialButton, socialProviders, type SocialProvider, type SocialToken } from '@/auth/social';
import { formatDateTime } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';

const STATUS_KEY = ['auth-social'];

export function SocialLoginCard() {
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [error, setError] = useState<string | null>(null);
  const status = useQuery({ queryKey: STATUS_KEY, queryFn: () => api.get<SocialStatus>('/auth/social') });
  const link = useMutation({
    onError: (e) => setError(errorMessage(e)),
    mutationFn: (token: SocialToken) =>
      api.post<SocialStatus>('/auth/social/link', { provider: token.provider, idToken: token.idToken, nonce: token.nonce }),
    onSuccess: (answer, token) => {
      queryClient.setQueryData(STATUS_KEY, answer);
      toast.success(`Conta ${providerNames[token.provider]} conectada.`);
    },
  });

  // The providers both this build and the API offer
  const offered = socialProviders.filter((provider) => status.data?.providers.includes(provider));
  const linked = new Map((status.data?.identities ?? []).map((identity) => [identity.provider as SocialProvider, identity]));
  if (status.isSuccess && offered.length === 0 && linked.size === 0 && status.data.enabled) return null;

  const unlink = (provider: SocialProvider) =>
    confirm({
      title: `Desconectar a conta ${providerNames[provider]}?`,
      description: `Você deixa de entrar com ${providerNames[provider]}; o e-mail e a senha continuam valendo.`,
      confirmLabel: 'Desconectar',
      destructive: true,
      action: async () => {
        const answer = await api.delete<SocialStatus>(`/auth/social/${provider}`);
        queryClient.setQueryData(STATUS_KEY, answer);
        toast.success(`Conta ${providerNames[provider]} desconectada.`);
      },
    });

  return (
    <Card className="max-w-2xl">
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <LinkSimple className="size-4.5 text-primary" /> Entrar com Google e Apple
          {status.data && !status.data.enabled && <Badge variant="secondary">Desativado</Badge>}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        {status.isPending ? (
          <Skeleton className="h-16" />
        ) : status.error ? (
          <FormAlert message={errorMessage(status.error)} />
        ) : !status.data.enabled ? (
          <p className="text-sm text-muted-foreground">
            O login com Google e Apple foi desativado nesta conta
            {status.data.disabledBy === 'platform' ? ' pelo suporte' : ' pelo proprietário da empresa'}
            {status.data.disabledAt ? ` em ${formatDateTime(status.data.disabledAt)}` : ''}. Entre com o seu e-mail e a sua senha. Para
            reativar, fale com {status.data.disabledBy === 'platform' ? 'o suporte' : 'o proprietário da empresa'}.
          </p>
        ) : (
          <>
            <p className="text-sm text-muted-foreground">
              Opcional: entre com a sua conta Google ou Apple em vez de digitar a senha. O e-mail e a senha continuam valendo. Uma conta com
              o mesmo e-mail daqui é conectada no primeiro login; conecte aqui uma de outro e-mail (ou com o e-mail oculto da Apple).
            </p>
            <FormAlert message={error} onClose={() => setError(null)} />
            <ul className="divide-y rounded-lg border border-border">
              {[...new Set<SocialProvider>([...offered, ...linked.keys()])].map((provider) => {
                const identity = linked.get(provider);
                return (
                  <li key={provider} className="flex flex-wrap items-center gap-3 p-3">
                    <div className="min-w-0 flex-1">
                      <p className="text-sm font-medium">{providerNames[provider]}</p>
                      <p className="truncate text-xs text-muted-foreground">
                        {identity
                          ? `${identity.email ?? 'E-mail oculto'} · conectada em ${formatDateTime(identity.createdAt)}${
                              identity.lastUsedAt ? ` · último uso ${formatDateTime(identity.lastUsedAt)}` : ''
                            }`
                          : 'Não conectada'}
                      </p>
                    </div>
                    {identity ? (
                      <Button variant="outline" size="sm" className="text-destructive" onClick={() => void unlink(provider)}>
                        <LinkBreak /> Desconectar
                      </Button>
                    ) : (
                      <div className="w-full sm:w-64">
                        <SocialButton
                          provider={provider}
                          label="link"
                          disabled={link.isPending}
                          onToken={(token) => {
                            setError(null);
                            link.mutate(token);
                          }}
                          onError={setError}
                        />
                      </div>
                    )}
                  </li>
                );
              })}
            </ul>
          </>
        )}
      </CardContent>
    </Card>
  );
}
