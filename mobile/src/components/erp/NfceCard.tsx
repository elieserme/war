/**
 * The NFC-e of a sale in Venda concluída (11 §14, 13 §4.5), for the user with fiscal.issue: the
 * document kept on the device (nfce.ts), asked again at the API every 3 s while the SEFAZ works on
 * it. "Emitir NFC-e" for a sale sent without it, "Emitir de novo" after a refusal. With the
 * preference on, the NFC-e of a sale sent is asked at once here; that of a sale kept waits in the
 * outbox behind the sale. Authorized, the receipt is asked again: it becomes the DANFE NFC-e.
 * Issued here in contingência off-line (13 §4.6), it shows the number until the API answers.
 */
import React, {useEffect, useRef} from 'react';
import {ActivityIndicator} from 'react-native';
import {useMutation, useQuery, useQueryClient} from '@tanstack/react-query';

import {Block, Button, Text} from '..';
import Notice from './Notice';
import {api, ApiError, errorMessage, NetworkError} from '../../api/client';
import type {FiscalDocument} from '../../api/types';
import {useTheme, useTranslation} from '../../hooks';
import {useSyncHandles} from '../../sync/context';
import type {OutboxError} from '../../sync/engine';
import {apiHttp} from '../../sync/http';
import {isSigned, refreshSigned, terminal} from '../../sync/signed';
import {nfceOffline} from '../../sync/contingency';
import {keepNfce, keptNfce, NFCE_KIND, nfceFailed, nfceMessage, nfcePath, nfceWaiting} from '../../sync/nfce';

interface Props {
  saleId: string;
  /** The sale was kept on the device (offline) */
  local: boolean;
  /** Not sent yet: the NFC-e waits for it */
  provisional: boolean;
  /** The NFC-e goes with the sale (the preference of the device) */
  auto: boolean;
  onAuthorized: () => void;
}

export default function NfceCard({saleId, local, provisional, auto, onAuthorized}: Props) {
  const {t} = useTranslation();
  const {colors, sizes} = useTheme();
  const {db, engine} = useSyncHandles();
  const queryClient = useQueryClient();

  const state = useQuery({
    queryKey: ['nfce', saleId],
    queryFn: async () => {
      let doc = await keptNfce(db, saleId);
      if (doc && (nfceWaiting(doc) || (isSigned(doc) && ['authorized', 'error'].includes(doc.status)))) {
        try {
          if (db && isSigned(doc)) doc = await refreshSigned(db, apiHttp, doc);
          else {
            doc = await api.post<FiscalDocument>(`/fiscal-documents/${doc.id}/refresh`, {});
            await keepNfce(db, doc);
          }
        } catch (error) {
          // Offline, or the API refused the consultation: the kept one is shown, asked again later
          if (!(error instanceof NetworkError) && !(error instanceof ApiError)) throw error;
        }
      }
      const queued = engine ? ((await engine.items(0)).find((item) => item.kind === NFCE_KIND && item.entity_id === saleId) ?? null) : null;
      return {doc, queued, signed: !!(db && await terminal(db))};
    },
    refetchInterval: (query) => {
      const data = query.state.data;
      if (!data) return false;
      if (data.doc) return nfceWaiting(data.doc) || nfceOffline(data.doc) ? 3_000 : false;
      return data.queued?.status === 'pending' ? 3_000 : false;
    },
  });

  const issue = useMutation({
    mutationFn: async () => {
      const doc = await api.post<FiscalDocument>(nfcePath(saleId), {});
      await keepNfce(db, doc);
      return doc;
    },
    onSettled: () => queryClient.invalidateQueries({queryKey: ['nfce', saleId]}),
  });

  // The preference on and the sale sent from here: asked once, at once
  const tried = useRef(false);
  const data = state.data;
  useEffect(() => {
    if (auto && !data?.signed && !local && !tried.current && data && !data.doc && !data.queued) {
      tried.current = true;
      issue.mutate();
    }
  }, [auto, local, data, issue]);

  const doc = data?.doc ?? null;
  const authorized = doc?.status === 'authorized';
  useEffect(() => {
    if (authorized || (doc && isSigned(doc) && (nfceFailed(doc) || doc.status === 'cancelled' || doc.status === 'cancelling'))) onAuthorized();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [authorized, doc?.status]);

  const button = (label: string) => (
    <Button outlined primary marginTop={sizes.s} disabled={issue.isPending || provisional} onPress={() => issue.mutate()}>
      {issue.isPending ? (
        <ActivityIndicator color={String(colors.primary)} />
      ) : (
        <Text primary bold transform="uppercase">
          {label}
        </Text>
      )}
    </Button>
  );

  // Why the system refused the NFC-e kept in the outbox
  const refusal = () => {
    try {
      return (JSON.parse(data?.queued?.error ?? '{}') as OutboxError).message ?? '';
    } catch {
      return '';
    }
  };

  let body: React.ReactNode;
  if (state.isPending) body = <ActivityIndicator color={String(colors.primary)} />;
  else if (doc && nfceWaiting(doc))
    body = (
      <Block flex={0} row align="center">
        <ActivityIndicator color={String(colors.primary)} />
        <Text size={14} marginLeft={sizes.s}>
          {doc.status === 'cancelling' ? 'Cancelamento em andamento' : isSigned(doc) ? 'Homologação • Aguardando autorização' : t('nfce.waiting')}
        </Text>
      </Block>
    );
  else if (doc && nfceOffline(doc))
    body = (
      <>
        <Text size={14} semibold>
          {t('nfce.offline', {number: doc.number ?? '', series: doc.series ?? ''})}
        </Text>
        {data?.queued?.status === 'conflict' ? (
          <Notice message={t('nfce.refused', {message: refusal() || '—'})} />
        ) : (
          <Text size={12} gray>
            {isSigned(doc) ? 'Homologação sem valor fiscal. Aguardando envio à central.' : t('nfce.offlineHint')}
          </Text>
        )}
      </>
    );
  else if (doc && authorized)
    body = (
      <>
        <Text size={14} semibold success>
          {t('nfce.authorized', {number: doc.number ?? '', series: doc.series ?? ''})}
        </Text>
        {isSigned(doc) && (
          <Button outlined primary disabled={state.isFetching} onPress={() => void state.refetch()}>
            <Text primary bold>Consultar situação</Text>
          </Button>
        )}
        {doc.contingency ? (
          <Text size={12} gray>
            {t('nfce.contingency')}
          </Text>
        ) : null}
        {doc.environment !== 'producao' ? (
          <Text size={12} gray>
            {t('nfce.homologation')}
          </Text>
        ) : null}
      </>
    );
  else if (doc && nfceFailed(doc))
    body = (
      <>
        <Notice message={isSigned(doc) ? nfceMessage(doc) :
          t('nfce.failed', {status: t(`nfce.status.${doc.status}`), message: nfceMessage(doc) || '—'})} />
        {isSigned(doc) && doc.status === 'error' && (
          <Button outlined primary disabled={state.isFetching} onPress={() => void state.refetch()}>
            <Text primary bold>Consultar situação</Text>
          </Button>
        )}
        {!isSigned(doc) && button(t('nfce.issueAgain'))}
      </>
    );
  else if (doc) body = <Text size={14}>{t(`nfce.status.${doc.status}`)}</Text>;
  else if (data?.queued?.status === 'conflict') body = <Notice message={t('nfce.refused', {message: refusal() || '—'})} />;
  else if (data?.queued) body = <Text size={14} gray>{t('nfce.queued')}</Text>;
  else if (provisional) body = <Text size={14} gray>{t('nfce.afterSync')}</Text>;
  else if (data?.signed) body = <Text>Ative a emissão nas configurações antes de concluir a venda.</Text>;
  else body = button(t('nfce.issue'));

  return (
    <Block card flex={0} marginTop={sizes.sm} padding={sizes.sm}>
      <Text size={12} gray semibold transform="uppercase" marginBottom={sizes.xs}>
        {t('nfce.title')}
      </Text>
      {body}
      <Notice message={issue.isError ? errorMessage(issue.error) : null} />
    </Block>
  );
}
