/**
 * Fila de envio (13 §5.4), as the desktop's (12 §5.1): what was made on this device and did not
 * reach the system yet, what the system refused (with its message, to try again once corrected or
 * to discard) and the last items sent. "Sincronizar agora" wakes the sync.
 */
import React, {useCallback, useEffect, useState} from 'react';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import type {AppStackParams} from '../navigation/types';
import {Alert, RefreshControl} from 'react-native';

import {Block, Button, Text} from '../components';
import Notice from '../components/erp/Notice';
import SyncLine from '../components/erp/SyncLine';
import {useTheme, useTranslation} from '../hooks';
import {useSync} from '../hooks/useSync';
import {formatTime} from '../shared/format';
import type {OutboxError, OutboxItem} from '../sync/engine';

/** What the item is: the code of the record made here, when it has one */
function titleOf(item: OutboxItem, kind: string): string {
  try {
    const body = item.body ? (JSON.parse(item.body) as {code?: string; name?: string; number?: number}) : {};
    // The number of an NFC-e discarded (nfce_discard)
    const label = body.code ?? body.name ?? (body.number ? `nº ${body.number}` : undefined);
    return label ? `${kind} ${label}` : kind;
  } catch {
    return kind;
  }
}

function errorOf(item: OutboxItem): OutboxError | null {
  try {
    return item.error ? (JSON.parse(item.error) as OutboxError) : null;
  } catch {
    return null;
  }
}

export default function SyncQueue() {
  const {t} = useTranslation();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {engine, state, wake} = useSync();
  const [items, setItems] = useState<OutboxItem[]>([]);

  const load = useCallback(async () => {
    if (engine) setItems(await engine.items());
  }, [engine]);

  useEffect(() => {
    if (!engine) return;
    let alive = true;
    engine
      .items()
      .then((rows) => alive && setItems(rows))
      .catch(() => undefined);
    return () => {
      alive = false;
    };
  }, [engine, state?.pending, state?.conflicts, state?.syncedAt]);

  const retry = async (item: OutboxItem) => {
    await engine?.retry(item.id);
    await load();
    wake();
  };

  const discard = (item: OutboxItem) =>
    Alert.alert(t('sync.discardTitle'), t('sync.discardText'), [
      {text: t('common.cancel'), style: 'cancel'},
      {
        text: t('sync.discard'),
        style: 'destructive',
        onPress: () => void engine?.discard(item.id).then(async removed => {
          if (!removed) Alert.alert('Fila de envio', 'Não foi possível descartar. Concilie as NFC-e pendentes na central fiscal.');
          await load();
        }),
      },
    ]);

  const waiting = items.filter((item) => item.status !== 'sent');
  const sent = items.filter((item) => item.status === 'sent');

  const row = (item: OutboxItem) => {
    const error = errorOf(item);
    const refused = item.status === 'conflict';
    const statusColor = String(refused ? colors.danger : item.status === 'sent' ? colors.success : colors.warning);
    return (
      <Block key={item.id} flex={0} card padding={sizes.sm} marginBottom={sizes.sm}>
        <Block row flex={0} justify="space-between" align="center" marginBottom={sizes.xs}>
          <Text p semibold numberOfLines={1} style={{flex: 1, marginRight: sizes.s}}>
            {titleOf(item, t(`sync.kind.${item.kind}`, {defaultValue: item.kind}))}
          </Text>
          <Block
            flex={0}
            radius={999}
            paddingHorizontal={sizes.s + 2}
            paddingVertical={3}
            color={`${statusColor}1A`}
            style={{borderWidth: 1, borderColor: `${statusColor}40`}}>
            <Text size={11} semibold color={statusColor}>
              {t(`sync.status.${item.status}`)}
            </Text>
          </Block>
        </Block>
        <Text size={12} color={colors.muted}>
          {t('sync.madeAt', {time: formatTime(Date.parse(item.created_at))})}
          {item.next_try_at && !refused ? ` · ${t('sync.retryAt', {time: formatTime(Date.parse(item.next_try_at))})}` : ''}
        </Text>
        {item.kind === 'nfce' && item.path.startsWith('/fiscal/establishments/') ? (
          <Button outlined primary marginTop={sizes.s}
            onPress={() => navigation.navigate('SaleDone', {id: item.entity_id, local: true, nfce: true})}>
            <Text primary semibold>Consultar venda e comprovante</Text>
          </Button>
        ) : null}
        {error && item.status !== 'sent' ? (
          <Block flex={0} marginTop={sizes.s}>
            <Notice tone={refused ? 'danger' : 'warning'} message={error.message} />
          </Block>
        ) : null}
        {item.status !== 'sent' ? (
          <Block row flex={0} justify="flex-end" marginTop={sizes.xs}>
            {refused ? (
              <Button shadow={false} paddingHorizontal={sizes.sm} onPress={() => void retry(item)}>
                <Text semibold primary>
                  {t('sync.retry')}
                </Text>
              </Button>
            ) : null}
            <Button shadow={false} paddingHorizontal={sizes.sm} onPress={() => discard(item)}>
              <Text semibold danger>
                {t('sync.discard')}
              </Text>
            </Button>
          </Block>
        ) : null}
      </Block>
    );
  };

  return (
    <Block safe>
      <Block
        scroll
        padding={sizes.padding}
        contentContainerStyle={{paddingBottom: sizes.xxl}}
        refreshControl={<RefreshControl refreshing={state?.status === 'syncing'} onRefresh={wake} />}>
        <Block flex={0} marginBottom={sizes.sm}>
          <SyncLine state={state} />
          {state?.deviceNumber ? (
            <Text size={12} gray>
              {t('sync.device', {number: String(state.deviceNumber).padStart(3, '0')})}
            </Text>
          ) : null}
        </Block>
        {state?.held ? <Notice tone="warning" message={t('sync.held')} /> : null}
        <Button gradient={gradients.primary} marginBottom={sizes.m} disabled={!engine || state?.status === 'syncing'} onPress={wake}>
          <Text white bold transform="uppercase">
            {state?.status === 'syncing' ? t('sync.syncing') : t('sync.syncNow')}
          </Text>
        </Button>
        {waiting.length === 0 ? (
          <Text gray marginBottom={sizes.m}>
            {t('sync.empty')}
          </Text>
        ) : (
          <>
            <Text h5 semibold marginBottom={sizes.sm}>
              {t('sync.waitingTitle')}
            </Text>
            {waiting.map(row)}
          </>
        )}
        {sent.length ? (
          <>
            <Text h5 semibold marginTop={sizes.sm} marginBottom={sizes.sm}>
              {t('sync.sentTitle')}
            </Text>
            {sent.map(row)}
          </>
        ) : null}
      </Block>
    </Block>
  );
}
