/**
 * Carrinho da venda (07 §9.1, from the template's Shopping.tsx): the lines with the quantity
 * (whole numbers unless the product allows fractions), the price (changed only with
 * sales.discount_override) and the discount of each line; the customer; the general discount and
 * the totals, computed here at once and confirmed by POST /sales-orders/calculate. Pagamento goes
 * on; Salvar como orçamento saves it as a quote (07 §9.6). A tracked product (04 §6.3) takes its
 * lots or serial numbers on its line (LotsSheet): required to pay online, optional offline.
 */
import React, {useEffect, useState} from 'react';
import {ActivityIndicator, Alert, FlatList, StyleSheet} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueryClient} from '@tanstack/react-query';

import {Block, Button, Image, Input, Text} from '../components';
import LotsSheet from '../components/erp/LotsSheet';
import Notice from '../components/erp/Notice';
import {api, errorMessage, NetworkError} from '../api/client';
import {useServerTotals} from '../api/sales';
import type {SalesOrder} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {resendId} from '../lib/resendId';
import type {AppStackParams} from '../navigation/types';
import {addDays, cents, fromCents, formatMoney} from '../shared/format';
import {
  cartToBody,
  cartTotals,
  discountPercentOf,
  linesWithoutLots,
  MAX_DISCOUNT_WITHOUT_APPROVAL,
  stepQuantity,
  validQuantity,
  type CartLine,
} from '../shared/sale';
import {useOfflineWriter} from '../hooks/useSync';
import {addLot, isTracked, lotsProblem, lotsSummary} from '../shared/lots';

export default function Cart() {
  const {t} = useTranslation();
  const writer = useOfflineWriter('sales.offline');
  const {can} = useAuth();
  const {storeId} = useStore();
  const {cart, update, clear} = useCart();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const params = useRoute<RouteProp<AppStackParams, 'Cart'>>().params;
  const short = params?.short ?? {};
  const queryClient = useQueryClient();
  const editPrice = can('sales.discount_override');

  const local = cartTotals(cart);
  const {server, error, calculating} = useServerTotals(cart, storeId);
  const total = server ? cents(server.total) : local.total;
  const overLimit = discountPercentOf(local) > MAX_DISCOUNT_WITHOUT_APPROVAL + 1e-9 && !editPrice;
  const offline = error instanceof NetworkError;
  // Without connection, who may sells with the totals of the app (13 §4.1)
  const offlineSale = offline && !!writer;
  const invalid = cart.lines.find((line) => !validQuantity(line));
  // Online the lots of a tracked product go with the sale; offline the sale may go without (04 §6.3)
  const withoutLots = linesWithoutLots(cart.lines).length > 0;
  const ready =
    !!storeId && cart.lines.length > 0 && (!error || offlineSale) && !overLimit && !invalid && (!calculating || offlineSale) && (!withoutLots || offlineSale);
  const quoteReady = ready && !error;

  const setLine = (key: string, patch: Partial<CartLine>) =>
    update((current) => ({...current, lines: current.lines.map((line) => (line.key === key ? {...line, ...patch} : line))}));

  // The line whose lots are being given; the one waiting for a code read by the camera
  const [lotsFor, setLotsFor] = useState<string | null>(null);
  const [scanFor, setScanFor] = useState<string | null>(null);
  // A code read for a line comes back as a param (the "state from props" pattern): the sheet opens
  // again, and the code goes into the lots of the line
  const scanned = params?.scanned;
  const [seenScan, setSeenScan] = useState(scanned?.at);
  const [read, setRead] = useState<{key: string; code: string} | null>(null);
  if (scanned && scanned.at !== seenScan) {
    setSeenScan(scanned.at);
    if (scanFor) {
      setRead({key: scanFor, code: scanned.code});
      setLotsFor(scanFor);
      setScanFor(null);
    }
  }
  useEffect(() => {
    if (!read) return;
    update((current) => ({
      ...current,
      lines: current.lines.map((line) => (line.key === read.key ? {...line, lots: addLot(line.lots, read.code, line.tracking ?? 'lot')} : line)),
    }));
  }, [read, update]);
  const lotsLine = cart.lines.find((line) => line.key === lotsFor && isTracked(line.tracking));

  const [quoteId] = useState(resendId);
  const quote = useSubmit({
    mutationFn: () => {
      const body = {...cartToBody(cart, storeId as string), status: 'quote', validUntil: addDays(15)};
      return api.post<SalesOrder>('/sales-orders', {...body, id: quoteId.of(body)});
    },
    onSuccess: (order) => {
      quoteId.clear();
      clear();
      queryClient.invalidateQueries({queryKey: ['sales-orders']});
      navigation.replace('SaleDone', {id: order.id, quote: true});
    },
  });

  const askClear = () =>
    Alert.alert(t('cart.clearTitle'), t('cart.clearMessage'), [
      {text: t('cart.cancel'), style: 'cancel'},
      {text: t('cart.clear'), style: 'destructive', onPress: clear},
    ]);

  const header = (
    <Block flex={0}>
      <Block card flex={0} row align="center" justify="space-between" marginBottom={sizes.sm}>
        <Block>
          <Text size={12} gray>
            {t('cart.customer')}
          </Text>
          <Text p semibold numberOfLines={1}>
            {cart.customer?.name ?? t('cart.finalConsumer')}
          </Text>
        </Block>
        <Button flex={0} shadow={false} paddingHorizontal={sizes.s + 4} height={36} radius={10} color={colors.primarySoft} onPress={() => navigation.navigate('CustomerPicker')}>
          <Text size={13} primary semibold>
            {t('cart.change')}
          </Text>
        </Button>
      </Block>
      <Block row flex={0} marginBottom={sizes.sm}>
        <Button flex={1} gradient={gradients.primary} marginRight={sizes.s} onPress={() => navigation.navigate('Stock', {pick: true})}>
          <Text white semibold>
            {t('cart.addProduct')}
          </Text>
        </Button>
        <Button flex={0} gradient={gradients.secondary} paddingHorizontal={sizes.sm} onPress={() => navigation.navigate('Scan', {pick: true})}>
          <Text white semibold>
            {t('cart.scan')}
          </Text>
        </Button>
      </Block>
    </Block>
  );

  const renderLine = ({item}: {item: CartLine}) => {
    const wrong = !validQuantity(item);
    return (
      <Block card flex={0} marginBottom={sizes.sm}>
        <Block row flex={0} align="flex-start">
          {item.imageThumbUrl ? <Image source={{uri: item.imageThumbUrl}} width={48} height={48} marginRight={sizes.s} /> : null}
          <Block>
            <Text p semibold numberOfLines={2}>
              {item.name}
            </Text>
            <Text size={12} gray>
              {item.sku}
            </Text>
          </Block>
          <Button flex={0} shadow={false} width={32} height={32} radius={8} color={colors.surface} onPress={() => update((c) => ({...c, lines: c.lines.filter((l) => l.key !== item.key)}))} accessibilityLabel={t('cart.remove')}>
            <Image source={assets.close} color={colors.muted} radius={0} width={11} height={11} />
          </Button>
        </Block>
        {short[item.key] ? <Notice message={`${t('cart.short')}: ${short[item.key]}`} /> : null}
        <Block row flex={0} align="flex-end" marginTop={sizes.s + 4}>
          <Block flex={0} width={136} marginRight={sizes.s}>
            <Text size={12} color={colors.muted} marginBottom={4}>
              {t('cart.quantity')}
            </Text>
            <Block row flex={0} align="center">
              <Button
                flex={0}
                shadow={false}
                width={34}
                height={sizes.inputHeight}
                radius={10}
                color={colors.surface}
                style={{borderWidth: 1, borderColor: String(colors.border)}}
                marginRight={4}
                onPress={() => update((c) => ({...c, lines: stepQuantity(c.lines, item.key, -1)}))}
                accessibilityLabel="−1">
                <Text h5 primary>
                  −
                </Text>
              </Button>
              <Block>
                <Input
                  danger={wrong}
                  value={item.quantity}
                  keyboardType={item.allowFraction ? 'decimal-pad' : 'number-pad'}
                  onChangeText={(quantity) => setLine(item.key, {quantity})}
                  accessibilityLabel={t('cart.quantity')}
                />
              </Block>
              <Button
                flex={0}
                shadow={false}
                width={34}
                height={sizes.inputHeight}
                radius={10}
                color={colors.surface}
                style={{borderWidth: 1, borderColor: String(colors.border)}}
                marginLeft={4}
                onPress={() => update((c) => ({...c, lines: stepQuantity(c.lines, item.key, 1)}))}
                accessibilityLabel="+1">
                <Text h5 primary>
                  +
                </Text>
              </Button>
            </Block>
          </Block>
          <Block marginRight={sizes.s}>
            <Text size={12} color={colors.muted} marginBottom={4}>
              {t('cart.unitPrice')}
            </Text>
            <Input
              value={item.unitPrice}
              editable={editPrice}
              keyboardType="decimal-pad"
              onChangeText={(unitPrice) => setLine(item.key, {unitPrice})}
              accessibilityLabel={t('cart.unitPrice')}
            />
          </Block>
          <Block flex={0} width={72}>
            <Text size={12} color={colors.muted} marginBottom={4}>
              {t('cart.discount')}
            </Text>
            <Input
              value={item.discountPercent}
              keyboardType="decimal-pad"
              placeholder="0"
              onChangeText={(discountPercent) => setLine(item.key, {discountPercent})}
              accessibilityLabel={t('cart.discount')}
            />
          </Block>
        </Block>
        {wrong ? (
          <Text size={12} danger marginTop={sizes.xs}>
            {item.allowFraction ? t('cart.invalidQuantity') : t('cart.wholeQuantity')}
          </Text>
        ) : null}
        {isTracked(item.tracking) ? lotsButton(item) : null}
      </Block>
    );
  };

  const lotsButton = (item: CartLine) => {
    const tracking = item.tracking ?? 'lot';
    const problem = lotsProblem(tracking, item.quantity, item.lots);
    const summary = lotsSummary(item.lots, tracking);
    return (
      <Button
        row
        flex={0}
        shadow={false}
        justify="space-between"
        marginTop={sizes.s}
        paddingHorizontal={sizes.s + 4}
        height={40}
        radius={10}
        color={problem ? `${String(colors.warning)}18` : colors.surface}
        style={{borderWidth: 1, borderColor: String(problem ? colors.warning : colors.border)}}
        onPress={() => setLotsFor(item.key)}
        accessibilityLabel={tracking === 'serial' ? t('lots.serials') : t('lots.lots')}>
        <Text size={13} semibold color={problem ? colors.warning : colors.text} numberOfLines={1} style={{flex: 1}}>
          {tracking === 'serial' ? t('lots.serials') : t('lots.lots')}: {summary || t('lots.none')}
        </Text>
        <Text size={13} primary semibold marginLeft={sizes.s}>
          {t('cart.change')}
        </Text>
      </Button>
    );
  };

  const row = (label: string, value: number, bold = false) => (
    <Block
      row
      flex={0}
      align="center"
      justify="space-between"
      paddingVertical={bold ? sizes.xs + 2 : 2}
      marginTop={bold ? sizes.xs : 0}
      style={bold ? {borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: String(colors.border)} : undefined}>
      <Text semibold={bold} p={bold} color={bold ? colors.text : colors.muted}>
        {label}
      </Text>
      <Text bold={bold} h5={bold} primary={bold} color={bold ? undefined : colors.text}>
        {formatMoney(fromCents(value))}
      </Text>
    </Block>
  );

  return (
    <Block>
      <FlatList
        data={cart.lines}
        keyExtractor={(line) => line.key}
        renderItem={renderLine}
        keyboardShouldPersistTaps="handled"
        contentContainerStyle={{padding: sizes.padding, paddingBottom: sizes.l}}
        ListHeaderComponent={header}
        ListEmptyComponent={
          <Block card flex={0} align="center" padding={sizes.m}>
            <Text p semibold>
              {t('cart.empty')}
            </Text>
            <Text gray center>
              {t('cart.emptyHint')}
            </Text>
          </Block>
        }
      />
      {cart.lines.length ? (
        <Block flex={0} color={colors.card} padding={sizes.padding} style={{borderTopWidth: 1, borderTopColor: String(colors.border)}}>
          {offline ? (
            <Notice tone="warning" message={offlineSale ? t('cart.offlineSale') : t('cart.offline')} />
          ) : error ? (
            <Notice message={errorMessage(error)} />
          ) : overLimit ? (
            <Notice tone="warning" message={t('cart.overLimit', {max: MAX_DISCOUNT_WITHOUT_APPROVAL})} />
          ) : withoutLots ? (
            <Notice tone="warning" message={t('lots.missingInSale')} />
          ) : null}
          <Block row flex={0} align="center" justify="space-between" marginBottom={sizes.xs}>
            <Text>{t('cart.generalDiscount')}</Text>
            <Block flex={0} width={88}>
              <Input
                value={cart.discountPercent}
                keyboardType="decimal-pad"
                placeholder="0"
                onChangeText={(discountPercent) => update((c) => ({...c, discountPercent}))}
                accessibilityLabel={t('cart.generalDiscount')}
              />
            </Block>
          </Block>
          {row(t('cart.subtotal'), server ? cents(server.subtotal) : local.subtotal)}
          {row(t('cart.discounts'), server ? cents(server.discountAmount) : local.discount)}
          {row(t('cart.total'), total, true)}
          {calculating ? (
            <Block row flex={0} align="center">
              <ActivityIndicator size="small" color={String(colors.primary)} />
              <Text size={12} gray marginLeft={sizes.xs}>
                {t('cart.calculating')}
              </Text>
            </Block>
          ) : null}
          {quote.isError ? <Notice message={errorMessage(quote.error)} /> : null}
          <Button gradient={gradients.primary} marginTop={sizes.sm} disabled={!ready} style={{opacity: ready ? 1 : 0.5}} onPress={() => navigation.navigate('Payment')}>
            <Text white bold transform="uppercase">
              {t('cart.pay')} · {formatMoney(fromCents(total))}
            </Text>
          </Button>
          <Block row flex={0} justify="space-between" marginTop={sizes.xs}>
            <Button flex={0} shadow={false} height={38} disabled={!quoteReady || quote.isPending} onPress={() => quote.mutate()}>
              <Text primary semibold style={{opacity: quoteReady ? 1 : 0.5}}>
                {quote.isPending ? '…' : t('cart.saveQuote')}
              </Text>
            </Button>
            <Button flex={0} shadow={false} height={38} onPress={askClear}>
              <Text danger semibold>
                {t('cart.clear')}
              </Text>
            </Button>
          </Block>
        </Block>
      ) : null}
      <LotsSheet
        line={lotsLine ? {...lotsLine, tracking: lotsLine.tracking ?? 'lot'} : null}
        storeId={storeId}
        onChange={(key, lots) => setLine(key, {lots})}
        onClose={() => setLotsFor(null)}
        onScan={() => {
          setScanFor(lotsFor);
          setLotsFor(null);
          navigation.navigate('Scan', {returnTo: 'Cart'});
        }}
      />
    </Block>
  );
}
