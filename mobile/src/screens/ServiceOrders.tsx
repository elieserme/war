/**
 * Ordens de serviço (07 §10.1): mine (the default) or all with service_orders.view_all, open,
 * completed or any, the search by code, customer, serial number or IMEI; each card shows the
 * status, the priority, the customer, the equipment and the promised date (late in red). The list
 * stays on the device for reading without connection (07 §10.5), and the photos waiting to go up
 * are counted on top.
 */
import React, {useMemo, useState} from 'react';
import {ActivityIndicator, FlatList, RefreshControl} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Input, Text} from '../components';
import Chips from '../components/erp/Chips';
import Notice from '../components/erp/Notice';
import OfflineNotice from '../components/erp/OfflineNotice';
import StatusChip from '../components/erp/StatusChip';
import {errorMessage, NetworkError} from '../api/client';
import {usePartnerNames, useServiceOrders, type OrderFilter} from '../api/serviceOrders';
import type {ServiceOrderStatus} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useDebounced} from '../hooks/useDebounced';
import {usePhotoQueue} from '../hooks/usePhotoQueue';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {formatDate} from '../shared/format';
import {equipmentSummary, OPEN_STATUSES, PRIORITY_LABEL} from '../shared/serviceOrder';
import {useOffline} from '../sync/context';

type Situation = 'open' | 'completed' | 'any';
const STATUSES: Record<Situation, ServiceOrderStatus[]> = {open: OPEN_STATUSES, completed: ['completed'], any: []};

export default function ServiceOrders() {
  const {t} = useTranslation();
  const noConnection = useOffline();
  const {can} = useAuth();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {waiting, flush, sending} = usePhotoQueue();

  const [scope, setScope] = useState<OrderFilter['scope']>('mine');
  const [situation, setSituation] = useState<Situation>('open');
  const [text, setText] = useState('');
  const q = useDebounced(text.trim());

  const list = useServiceOrders({scope, statuses: STATUSES[situation], q});
  const orders = useMemo(() => list.data?.pages.flatMap((page) => page.rows) ?? [], [list.data]);
  const names = usePartnerNames(orders.map((order) => order.customerId));
  const offline = (list.error instanceof NetworkError || noConnection) && !!list.data;

  return (
    <Block>
      <Block flex={0} color={colors.card} paddingHorizontal={sizes.padding} paddingTop={sizes.s + 2} paddingBottom={sizes.s} style={{borderBottomWidth: 1, borderBottomColor: colors.border}}>
        <Block row flex={0} align="center">
          <Block>
            <Input search value={text} placeholder={t('orders.search')} onChangeText={setText} autoCorrect={false} autoCapitalize="none" />
          </Block>
          {can('service_orders.create') ? (
            <Button gradient={gradients.primary} marginLeft={sizes.s} height={sizes.inputHeight} paddingHorizontal={sizes.sm} onPress={() => navigation.navigate('ServiceOrderNew')}>
              <Text white semibold>
                {t('orders.new')}
              </Text>
            </Button>
          ) : null}
        </Block>
        {can('service_orders.view_all') ? (
          <Chips
            options={[
              {value: 'mine', label: t('orders.mine')},
              {value: 'all', label: t('orders.all')},
            ]}
            value={scope}
            onChange={setScope}
          />
        ) : null}
        <Chips
          options={[
            {value: 'open', label: t('orders.open')},
            {value: 'completed', label: t('orders.completed')},
            {value: 'any', label: t('orders.any')},
          ]}
          value={situation}
          onChange={setSituation}
        />
      </Block>

      <FlatList
        data={orders}
        keyExtractor={(order) => order.id}
        contentContainerStyle={{padding: sizes.padding, paddingBottom: sizes.xxl}}
        keyboardShouldPersistTaps="handled"
        onEndReachedThreshold={0.4}
        onEndReached={() => list.hasNextPage && !list.isFetchingNextPage && list.fetchNextPage()}
        refreshControl={<RefreshControl refreshing={list.isRefetching && !list.isFetchingNextPage} onRefresh={() => void list.refetch()} />}
        renderItem={({item}) => (
          <Block card flex={0} padding={0} marginBottom={sizes.sm} overflow="hidden">
            <Button flex={0} shadow={false} align="flex-start" padding={sizes.sm + 2} onPress={() => navigation.navigate('ServiceOrder', {id: item.id, code: item.code})}>
              <Block row flex={0} width="100%" justify="space-between" align="center" marginBottom={sizes.s}>
                <Text p bold>
                  {item.code}
                </Text>
                <StatusChip status={item.status} />
              </Block>
              <Text p semibold numberOfLines={1}>
                {names.get(item.customerId) ?? item.contactName ?? ''}
              </Text>
              {equipmentSummary(item) ? (
                <Text size={13} color={colors.muted} marginTop={2} numberOfLines={1}>
                  {equipmentSummary(item)}
                </Text>
              ) : null}
              <Text size={13} color={colors.muted} marginTop={2} numberOfLines={1}>
                {item.reportedIssue}
              </Text>
              <Block row flex={0} align="center" marginTop={sizes.s}>
                <Text size={12} semibold color={item.priority === 'urgent' || item.priority === 'high' ? colors.warning : colors.muted}>
                  {PRIORITY_LABEL[item.priority]}
                </Text>
                {item.promisedAt ? (
                  <Text size={12} marginLeft={sizes.sm} semibold={item.overdue} color={item.overdue ? colors.danger : colors.muted}>
                    {item.overdue ? `${t('orders.overdue')} · ` : ''}
                    {t('orders.promised', {date: formatDate(item.promisedAt)})}
                  </Text>
                ) : null}
              </Block>
            </Button>
          </Block>
        )}
        ListHeaderComponent={
          <Block flex={0}>
            {waiting.length ? (
              <Block row flex={0} align="center" justify="space-between" marginBottom={sizes.sm}>
                <Block>
                  <Notice tone="info" message={t('orders.queued', {count: waiting.length})} />
                </Block>
                <Button flex={0} shadow={false} marginLeft={sizes.s} disabled={sending} onPress={() => void flush()}>
                  <Text primary semibold>
                    {sending ? t('orders.sending') : t('orders.sendNow')}
                  </Text>
                </Button>
              </Block>
            ) : null}
            {offline ? <OfflineNotice error={list.error} updatedAt={list.dataUpdatedAt} /> : null}
            {list.isError && !offline ? <Notice message={errorMessage(list.error)} /> : null}
          </Block>
        }
        ListEmptyComponent={
          list.isPending ? (
            <ActivityIndicator color={String(colors.primary)} />
          ) : list.isError ? undefined : (
            <Text center gray>
              {t('orders.empty')}
            </Text>
          )
        }
        ListFooterComponent={list.isFetchingNextPage ? <ActivityIndicator color={String(colors.primary)} /> : undefined}
      />
    </Block>
  );
}
