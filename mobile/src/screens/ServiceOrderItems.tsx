/**
 * Peças e serviços da OS (07 §10.3): the lines of the order, each with its quantity, price and
 * discount; a part or a service found by name or read by the camera goes in at the price of now
 * (one more if already there). Salvar replaces the items (PUT /service-orders/{id}/items: a line
 * kept keeps its id, so the parts already taken from the stock stay so); the totals are the API's.
 */
import React, {useEffect, useMemo, useState} from 'react';
import {ActivityIndicator, FlatList} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Modal, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {useCacheServiceOrder, useServiceOrder} from '../api/serviceOrders';
import {lookupProduct, useProducts, type ProductKind} from '../api/stock';
import type {ServiceOrder} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useDebounced} from '../hooks/useDebounced';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import type {AppStackParams} from '../navigation/types';
import {formatMoney, fromCents} from '../shared/format';
import {addItem, itemLines, itemsBody, itemTotals, type ItemLine} from '../shared/serviceOrder';
import {useLocalDb} from '../sync/context';

export default function ServiceOrderItems() {
  const {t} = useTranslation();
  const db = useLocalDb();
  const {company} = useAuth();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id, scanned} = useRoute<RouteProp<AppStackParams, 'ServiceOrderItems'>>().params;
  const queryClient = useQueryClient();
  const query = useServiceOrder(id);

  const [lines, setLines] = useState<ItemLine[] | null>(null);
  // The lines of the order once it is read; then the ones being edited
  if (lines === null && query.data) setLines(itemLines(query.data.items));
  const current = useMemo(() => lines ?? [], [lines]);

  const [kind, setKind] = useState<ProductKind | null>(null);
  const [text, setText] = useState('');
  const q = useDebounced(text.trim());
  const search = useProducts(q, kind ?? 'product', kind ? company?.id : undefined);
  const products = useMemo(() => search.data?.pages.flatMap((page) => page.rows) ?? [], [search.data]);

  // A code read by the camera comes back as a param: looked up and added (once per read)
  const [notice, setNotice] = useState<string | null>(null);
  const code = scanned?.code;
  const at = scanned?.at;
  useEffect(() => {
    if (!code || !at) return;
    let alive = true;
    lookupProduct(code, db)
      .then((product) => {
        if (!alive) return;
        if (product) setLines((list) => addItem(list ?? [], product));
        setNotice(product ? null : t('scan.notFound', {code}));
      })
      .catch((error) => alive && setNotice(errorMessage(error)));
    return () => {
      alive = false;
    };
  }, [code, at, t, db]);

  const patch = (key: string, value: Partial<ItemLine>) => setLines((list) => (list ?? []).map((line) => (line.key === key ? {...line, ...value} : line)));
  const totals = itemTotals(current);

  const cacheOrder = useCacheServiceOrder();
  const save = useSubmit({
    mutationFn: () => api.put<ServiceOrder>(`/service-orders/${id}/items`, {items: itemsBody(current)}),
    onSuccess: async (order) => {
      await cacheOrder(order);
      navigation.goBack();
    },
  });

  if (!lines) {
    return (
      <Block justify="center" align="center" padding={sizes.padding}>
        {query.isError ? <Notice message={errorMessage(query.error)} /> : <ActivityIndicator color={String(colors.primary)} />}
      </Block>
    );
  }

  return (
    <Block>
      <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled" contentContainerStyle={{paddingBottom: sizes.xxl}}>
        <Notice tone="warning" message={notice} />
        {current.length === 0 ? (
          <Text gray marginBottom={sizes.sm}>
            {t('order.noItems')}
          </Text>
        ) : null}
        {current.map((line) => (
          <Block key={line.key} card flex={0} marginBottom={sizes.sm}>
            <Block row flex={0} justify="space-between" align="center">
              <Block>
                <Text semibold numberOfLines={2}>
                  {line.name}
                </Text>
                <Text size={12} gray>
                  {line.kind === 'service' ? t('stock.services') : t('stock.products')}
                </Text>
              </Block>
              <Button flex={0} shadow={false} height={32} onPress={() => setLines((list) => (list ?? []).filter((l) => l.key !== line.key))}>
                <Text size={13} danger semibold>
                  {t('payment.remove')}
                </Text>
              </Button>
            </Block>
            <Block row flex={0} marginTop={sizes.s}>
              <Block marginRight={sizes.s}>
                <Input label={t('cart.quantity')} value={line.quantity} keyboardType="decimal-pad" onChangeText={(quantity) => patch(line.key, {quantity})} />
              </Block>
              <Block marginRight={sizes.s}>
                <Input label={t('cart.unitPrice')} value={line.unitPrice} keyboardType="decimal-pad" onChangeText={(unitPrice) => patch(line.key, {unitPrice})} />
              </Block>
              <Block>
                <Input label={t('order.discount')} value={line.discount} keyboardType="decimal-pad" onChangeText={(discount) => patch(line.key, {discount})} />
              </Block>
            </Block>
          </Block>
        ))}

        <Block row flex={0} marginBottom={sizes.s}>
          <Button flex={1} outlined primary marginRight={sizes.s} onPress={() => setKind('product')}>
            <Text primary bold>
              {t('order.addPart')}
            </Text>
          </Button>
          <Button flex={1} outlined primary onPress={() => setKind('service')}>
            <Text primary bold>
              {t('order.addService')}
            </Text>
          </Button>
        </Block>
        <Button gray onPress={() => navigation.navigate('Scan', {returnTo: 'ServiceOrderItems'})}>
          <Text white semibold>
            {t('order.scan')}
          </Text>
        </Button>
      </Block>

      <Block flex={0} color={colors.card} padding={sizes.padding} style={{borderTopWidth: 1, borderTopColor: String(colors.border)}}>
        <Block row flex={0} align="center" justify="space-between" marginBottom={sizes.sm}>
          <Text size={13} color={colors.muted}>
            {t('order.products')} {formatMoney(fromCents(totals.products))} · {t('order.services')} {formatMoney(fromCents(totals.services))}
          </Text>
          <Text h5 bold primary>{formatMoney(fromCents(totals.total))}</Text>
        </Block>
        <Notice message={save.isError ? errorMessage(save.error) : null} />
        <Button gradient={gradients.primary} disabled={save.isPending} onPress={() => save.mutate()}>
          {save.isPending ? (
            <ActivityIndicator color={String(colors.white)} />
          ) : (
            <Text white bold transform="uppercase">
              {t('order.saveItems')}
            </Text>
          )}
        </Button>
      </Block>

      <Modal visible={kind !== null} onRequestClose={() => setKind(null)}>
        <Input search value={text} placeholder={t('stock.search')} onChangeText={setText} autoCorrect={false} autoCapitalize="none" />
        <FlatList
          style={{maxHeight: sizes.height * 0.55, marginTop: sizes.s}}
          data={products}
          keyExtractor={(product) => product.id}
          keyboardShouldPersistTaps="handled"
          onEndReachedThreshold={0.4}
          onEndReached={() => search.hasNextPage && !search.isFetchingNextPage && search.fetchNextPage()}
          renderItem={({item}) => (
            <Button
              row
              shadow={false}
              justify="space-between"
              paddingHorizontal={sizes.sm}
              radius={12}
              color="rgba(255,255,255,0.06)"
              marginBottom={sizes.s}
              onPress={() => {
                setLines((list) => addItem(list ?? [], item));
                setKind(null);
              }}>
              <Text white numberOfLines={1} style={{flex: 1}}>
                {item.name}
              </Text>
              <Text white semibold marginLeft={sizes.s}>
                {formatMoney(item.salePrice)}
              </Text>
            </Button>
          )}
          ListEmptyComponent={
            search.isPending ? (
              <ActivityIndicator color={String(colors.white)} />
            ) : (
              <Text white center>
                {search.isError ? errorMessage(search.error) : q ? t('stock.emptySearch', {q}) : t('stock.empty')}
              </Text>
            )
          }
        />
      </Modal>
    </Block>
  );
}
