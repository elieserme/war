/**
 * Detalhe do produto (07 §8.3, from the template's Rental.tsx): the gallery, the prices (the cost
 * only with products.view_cost), the balance in each warehouse (the store of now first), the minimum
 * stock, the location, the lots or serial numbers in the stock and where each one is (a tracked
 * product, 04 §6.3) and the last movements (with stock.read). Kept on the device: a product
 * already seen opens offline, with "dados de HH:MM".
 */
import React from 'react';
import {ActivityIndicator, ScrollView, Share, StyleSheet} from 'react-native';
import {useRoute, type RouteProp} from '@react-navigation/native';
import {useQuery} from '@tanstack/react-query';

import {Block, Button, Image, Text} from '../components';
import Notice from '../components/erp/Notice';
import OfflineNotice from '../components/erp/OfflineNotice';
import {api, errorMessage} from '../api/client';
import {useProduct, useProductImages, useProductMovements, useProductStock} from '../api/stock';
import {useProductLots} from '../api/lots';
import ExpirationChip from '../components/erp/ExpirationChip';
import {isTracked, placesOf, trackingOf} from '../shared/lots';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {addProduct} from '../shared/sale';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {currentPrice, formatDateTime, formatMoney, formatQuantity, MOVEMENT_REASON, toNumber} from '../shared/format';
import {shareText, sortBalances} from '../shared/product';

export default function ProductDetail() {
  const {t} = useTranslation();
  const {can} = useAuth();
  const {storeId} = useStore();
  const {assets, colors, gradients, sizes} = useTheme();
  const {id} = useRoute<RouteProp<AppStackParams, 'Product'>>().params;
  const seeStock = can('stock.read');
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {update} = useCart();

  const product = useProduct(id);
  const images = useProductImages(id);
  const stock = useProductStock(id, seeStock);
  const movements = useProductMovements(id, seeStock);
  const p = product.data;
  const tracking = trackingOf(p);
  const lots = useProductLots(id, seeStock && isTracked(tracking));
  const category = useQuery({
    queryKey: ['category', p?.categoryId],
    enabled: !!p?.categoryId,
    retry: false,
    queryFn: () => api.get<{name: string}>(`/product-categories/${p?.categoryId}`),
  });

  if (!p) {
    return (
      <Block padding={sizes.padding} justify="center">
        {product.isError ? <Notice message={errorMessage(product.error)} /> : <ActivityIndicator color={String(colors.primary)} />}
      </Block>
    );
  }

  const {price, promo} = currentPrice(p);
  const gallery = images.data?.length ? images.data.map((image) => image.url) : p.imageUrl ? [p.imageUrl] : [];
  const stocked = p.kind === 'product' && p.controlsStock;
  const cost = can('products.view_cost') ? (p.averageCost ?? p.costPrice) : null;

  const info: [string, string | null | undefined][] = [
    [t('product.sku'), p.sku],
    [t('product.barcode'), p.barcode],
    [t('product.category'), category.data?.name],
    [t('product.location'), p.location],
    [t('lots.tracking'), isTracked(tracking) ? t(`lots.tracking_${tracking}`) : null],
    [t('product.minStock'), stocked ? formatQuantity(p.minStock) : null],
    [t('product.cost'), cost !== null ? formatMoney(cost) : null],
  ];

  return (
    <Block scroll showsVerticalScrollIndicator={false} contentContainerStyle={{paddingBottom: sizes.xxl}}>
      {gallery.length ? (
        <ScrollView horizontal pagingEnabled showsHorizontalScrollIndicator={false}>
          {gallery.map((uri) => (
            <Image key={uri} resizeMode="contain" source={{uri}} width={sizes.width} height={sizes.width * 0.75} radius={0} color={undefined} />
          ))}
        </ScrollView>
      ) : (
        <Block flex={0} height={sizes.width * 0.4} align="center" justify="center" color={colors.surface}>
          <Image source={assets.image} color={colors.gray} radius={0} width={32} height={32} />
        </Block>
      )}

      <Block padding={sizes.padding}>
        <OfflineNotice error={product.error} updatedAt={product.dataUpdatedAt} />

        <Text h4 bold marginBottom={sizes.xs}>
          {p.name}
        </Text>
        {!p.active || p.kind === 'service' ? (
          <Text size={12} gray marginBottom={sizes.s}>
            {[p.kind === 'service' ? t('product.service') : null, !p.active ? t('product.inactive') : null].filter(Boolean).join(' · ')}
          </Text>
        ) : null}

        <Block row flex={0} align="flex-end" marginBottom={promo ? sizes.xs : sizes.sm + 2}>
          <Text h3 bold primary>
            {formatMoney(price)}
          </Text>
          {promo ? (
            <Text size={14} gray marginLeft={sizes.s} marginBottom={4} style={{textDecorationLine: 'line-through'}}>
              {formatMoney(p.salePrice)}
            </Text>
          ) : null}
        </Block>
        {promo ? (
          <Text size={12} primary semibold marginBottom={sizes.sm + 2}>
            {t('product.promo')}
            {p.promoEndsAt ? ` · ${formatDateTime(p.promoEndsAt)}` : ''}
          </Text>
        ) : null}

        <Block card flex={0} marginBottom={sizes.sm}>
          {info
            .filter(([, value]) => !!value)
            .map(([label, value], index, list) => (
              <Block
                key={label}
                row
                flex={0}
                justify="space-between"
                align="center"
                paddingVertical={sizes.s}
                style={index < list.length - 1 ? {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)} : undefined}>
                <Text color={colors.muted}>{label}</Text>
                <Text semibold style={{flexShrink: 1, textAlign: 'right'}} marginLeft={sizes.sm}>
                  {value}
                </Text>
              </Block>
            ))}
        </Block>

        {seeStock && stocked ? (
          <Block card flex={0} marginBottom={sizes.sm}>
            <Text p semibold marginBottom={sizes.s}>
              {t('product.stock')}
            </Text>
            {stock.isError && !stock.data ? <Notice message={errorMessage(stock.error)} /> : null}
            {stock.data?.length === 0 ? <Text gray>{t('product.noStock')}</Text> : null}
            {sortBalances(stock.data ?? [], storeId).map((row, index, list) => {
              const here = row.storeId === storeId;
              return (
                <Block
                  key={row.warehouseId}
                  flex={0}
                  paddingVertical={sizes.s}
                  style={[
                    {opacity: here ? 1 : 0.72},
                    index < list.length - 1 ? {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)} : undefined,
                  ]}>
                  <Text semibold marginBottom={4}>
                    {row.warehouseCode} · {row.warehouseName}
                    {here ? <Text size={12} primary>{`  ${t('product.thisStore')}`}</Text> : null}
                  </Text>
                  <Block row flex={0} justify="space-between">
                    <Text size={12} color={colors.muted}>
                      {t('product.physical')} {formatQuantity(row.quantity)}
                    </Text>
                    <Text size={12} color={colors.muted}>
                      {t('product.reserved')} {formatQuantity(row.reserved)}
                    </Text>
                    <Text size={12} semibold success={toNumber(row.available) > 0} danger={toNumber(row.available) <= 0}>
                      {t('product.available')} {formatQuantity(row.available)}
                    </Text>
                  </Block>
                </Block>
              );
            })}
          </Block>
        ) : null}

        {seeStock && stocked && isTracked(tracking) ? (
          <Block card flex={0} marginBottom={sizes.sm}>
            <Text p semibold marginBottom={sizes.s}>
              {tracking === 'serial' ? t('lots.serialsInStock') : t('lots.lotsInStock')}
            </Text>
            {lots.isError && !lots.data ? <Notice tone="warning" message={errorMessage(lots.error)} /> : null}
            {lots.data?.length === 0 ? <Text gray>{t('lots.noneInStock')}</Text> : null}
            {(lots.data ?? []).map((lot, index, list) => (
              <Button
                key={lot.id}
                flex={0}
                shadow={false}
                align="stretch"
                justify="flex-start"
                height={undefined}
                paddingVertical={sizes.s}
                radius={0}
                style={index < list.length - 1 ? {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)} : undefined}
                onPress={() => navigation.navigate('Lot', {id: lot.id, code: lot.code})}>
                <Block row flex={0} justify="space-between" align="center">
                  <Text semibold>{lot.code}</Text>
                  {tracking === 'serial' ? null : <Text semibold>{formatQuantity(lot.quantity)}</Text>}
                </Block>
                <ExpirationChip date={lot.expirationDate} />
                <Text size={12} color={colors.muted} marginTop={2}>
                  {placesOf(lot, storeId)
                    .map((place) => `${place.storeName} · ${place.warehouseCode}${tracking === 'serial' ? '' : ` (${formatQuantity(place.quantity)})`}`)
                    .join(' · ')}
                </Text>
              </Button>
            ))}
          </Block>
        ) : null}

        {seeStock && stocked ? (
          <Block card flex={0} marginBottom={sizes.m}>
            <Text p semibold marginBottom={sizes.s}>
              {t('product.movements')}
            </Text>
            {movements.data?.length === 0 ? <Text gray>{t('product.noMovements')}</Text> : null}
            {(movements.data ?? []).map((m, index, list) => (
              <Block
                key={m.id}
                row
                flex={0}
                align="center"
                justify="space-between"
                paddingVertical={sizes.s}
                style={index < list.length - 1 ? {borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: String(colors.border)} : undefined}>
                <Block marginRight={sizes.s}>
                  <Text semibold>{MOVEMENT_REASON[m.reason] ?? m.reason}</Text>
                  <Text size={12} color={colors.muted} marginTop={2}>
                    {formatDateTime(m.occurredAt)} · {m.warehouseCode}
                  </Text>
                </Block>
                <Text p semibold success={m.direction === 'in'} danger={m.direction === 'out'}>
                  {m.direction === 'in' ? '+' : '−'}
                  {formatQuantity(m.quantity)}
                </Text>
              </Block>
            ))}
          </Block>
        ) : null}

        {can('sales.create') && p.active ? (
          <Button
            gradient={gradients.primary}
            marginBottom={sizes.s}
            onPress={() => {
              update((cart) => ({...cart, lines: addProduct(cart.lines, p)}));
              navigation.navigate('Cart');
            }}>
            <Text white bold transform="uppercase">
              {t('product.addToSale')}
            </Text>
          </Button>
        ) : null}
        <Button outlined primary onPress={() => Share.share({message: shareText(p)})}>
          <Text primary bold transform="uppercase">
            {t('product.share')}
          </Text>
        </Button>
      </Block>
    </Block>
  );
}
