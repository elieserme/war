/**
 * O caminho de um lote ou número de série (04 §6.3, stock.read): the product, the expiration, where
 * it is now, and each movement from the oldest to the newest (from the purchase, with its
 * supplier, to the sale or service order, with its customer). A sale or service order opens in
 * the app when there is one. With connection; a lot already seen opens offline.
 */
import React from 'react';
import {ActivityIndicator, StyleSheet} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Text} from '../components';
import ExpirationChip from '../components/erp/ExpirationChip';
import Notice from '../components/erp/Notice';
import OfflineNotice from '../components/erp/OfflineNotice';
import {errorMessage} from '../api/client';
import {useLotTrace} from '../api/lots';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {formatDate, formatDateTime, formatDocument, formatQuantity, MOVEMENT_REASON} from '../shared/format';
import {PARTNER_ROLE, placesOf, SOURCE_LABEL, type StockLotEvent} from '../shared/lots';

export default function Lot() {
  const {t} = useTranslation();
  const {can} = useAuth();
  const {storeId} = useStore();
  const {colors, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id} = useRoute<RouteProp<AppStackParams, 'Lot'>>().params;
  const trace = useLotTrace(id);
  const data = trace.data;

  if (!data) {
    return (
      <Block padding={sizes.padding} justify="center">
        {trace.isError ? <Notice message={errorMessage(trace.error)} /> : <ActivityIndicator color={String(colors.primary)} />}
      </Block>
    );
  }

  const {lot, events} = data;
  const serial = lot.kind === 'serial';
  const places = placesOf(lot, storeId);

  // The document of the movement opens in the app when it has one (a service order)
  const open = (event: StockLotEvent) => {
    if (event.sourceType === 'service_order' && event.sourceId && can('service_orders.read')) {
      navigation.navigate('ServiceOrder', {id: event.sourceId, code: event.documentCode ?? undefined});
    }
  };

  const info: [string, string | null][] = [
    [t('lots.product'), `${lot.name} · ${lot.sku}`],
    [t('lots.kind'), serial ? t('lots.serial') : t('lots.lot')],
    [t('lots.manufactured'), lot.manufacturingDate ? formatDate(lot.manufacturingDate) : null],
    [t('lots.expiration'), lot.expirationDate ? formatDate(lot.expirationDate) : null],
    [t('product.location'), lot.location],
    [serial ? t('lots.status') : t('lots.inStock'), serial ? (Number(lot.quantity) > 0 ? t('lots.statusIn') : t('lots.statusOut')) : formatQuantity(lot.quantity)],
  ];

  return (
    <Block scroll padding={sizes.padding} contentContainerStyle={{paddingBottom: sizes.xxl}}>
      <OfflineNotice error={trace.error} updatedAt={trace.dataUpdatedAt} />
      <Text h4 bold>
        {lot.code}
      </Text>
      <Block row flex={0} marginTop={4} marginBottom={sizes.sm}>
        <ExpirationChip date={lot.expirationDate} />
      </Block>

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

      <Block card flex={0} marginBottom={sizes.sm}>
        <Text p semibold marginBottom={sizes.s}>
          {t('lots.whereNow')}
        </Text>
        {places.length === 0 ? <Text gray>{t('lots.outOfStock')}</Text> : null}
        {places.map((place) => (
          <Block key={place.warehouseId} row flex={0} justify="space-between" paddingVertical={4}>
            <Text style={{flex: 1}}>
              {place.storeName} · {place.warehouseCode} {place.warehouseName}
              {place.storeId === storeId ? <Text size={12} primary>{`  ${t('product.thisStore')}`}</Text> : null}
            </Text>
            {serial ? null : <Text semibold>{formatQuantity(place.quantity)}</Text>}
          </Block>
        ))}
      </Block>

      <Block card flex={0}>
        <Text p semibold marginBottom={sizes.s}>
          {t('lots.path')}
        </Text>
        {events.length === 0 ? <Text gray>{t('product.noMovements')}</Text> : null}
        {events.map((event, index) => {
          const inbound = event.direction === 'in';
          const color = String(inbound ? colors.success : colors.danger);
          const last = index === events.length - 1;
          return (
            <Block key={event.movementId} row flex={0}>
              <Block flex={0} width={18} align="center">
                <Block flex={0} width={10} height={10} radius={5} color={color} marginTop={5} />
                {last ? null : <Block width={2} color={String(colors.border)} />}
              </Block>
              <Button
                flex={1}
                shadow={false}
                align="stretch"
                justify="flex-start"
                paddingBottom={last ? 0 : sizes.sm}
                marginLeft={sizes.xs}
                disabled={event.sourceType !== 'service_order'}
                onPress={() => open(event)}>
                <Block row flex={0} justify="space-between">
                  <Text semibold style={{flex: 1}}>
                    {MOVEMENT_REASON[event.reason] ?? event.reason}
                    {event.documentCode ? ` · ${event.documentCode}` : ''}
                  </Text>
                  <Text semibold color={color} marginLeft={sizes.s}>
                    {inbound ? '+' : '−'}
                    {formatQuantity(event.quantity)}
                  </Text>
                </Block>
                <Text size={12} color={colors.muted}>
                  {formatDateTime(event.occurredAt)} · {event.storeName} · {event.warehouseCode}
                </Text>
                {event.partnerName ? (
                  <Text size={12}>
                    {PARTNER_ROLE[event.partnerRole ?? ''] ?? t('lots.partner')}: {event.partnerName}
                    {event.partnerDocument ? ` (${formatDocument(event.partnerDocument)})` : ''}
                  </Text>
                ) : event.sourceType && !event.documentCode ? (
                  <Text size={12} color={colors.muted}>
                    {SOURCE_LABEL[event.sourceType] ?? event.sourceType}
                  </Text>
                ) : null}
                {event.notes ? (
                  <Text size={12} color={colors.muted}>
                    {event.notes}
                  </Text>
                ) : null}
              </Button>
            </Block>
          );
        })}
      </Block>
    </Block>
  );
}
