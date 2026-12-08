/**
 * Entregar OS (07 §10.4.2): the payments of the total with the rules of the sale (the methods of
 * the PDV, the change of the cash, the installments, the authorization code, the crediário with its
 * first due date; cash needs the cash of the store open), or the payment term of the order (a
 * prazo), and the signature of the customer on the screen (PNG). Registrar entrega sends POST
 * /service-orders/{id}/deliver; then the order opens with the receipt of delivery.
 */
import React, {useRef, useState} from 'react';
import {ActivityIndicator, Modal as NativeModal, StyleSheet} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueryClient} from '@tanstack/react-query';
import SignatureScreen, {type SignatureViewRef} from 'react-native-signature-canvas';

import {Block, Button, Image, Input, Modal, Text} from '../components';
import Chips from '../components/erp/Chips';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {useCurrentCash, usePaymentMethods} from '../api/sales';
import {useCacheServiceOrder, useServiceOrder} from '../api/serviceOrders';
import type {PaymentMethod, ServiceOrder} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import type {AppStackParams} from '../navigation/types';
import {addDays, cents, decimalText, formatDate, formatMoney, fromCents, parseDateText, parseDecimal} from '../shared/format';
import {paymentBalance, rowsToPayments, type PaymentRow} from '../shared/sale';

const CARDS = ['credit_card', 'debit_card'];
let sequence = 0;

export default function ServiceOrderDeliver() {
  const {t} = useTranslation();
  const {can} = useAuth();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id} = useRoute<RouteProp<AppStackParams, 'ServiceOrderDeliver'>>().params;
  const queryClient = useQueryClient();
  const order = useServiceOrder(id).data;
  const methods = usePaymentMethods();

  const total = order ? cents(order.total) : 0;
  const [mode, setMode] = useState<'now' | 'term'>('now');
  const [rows, setRows] = useState<PaymentRow[]>([]);
  const [dueText, setDueText] = useState<Record<string, string>>({});
  const [choosing, setChoosing] = useState(false);
  const [signing, setSigning] = useState(false);
  const [signature, setSignature] = useState<string | null>(null);
  const pad = useRef<SignatureViewRef>(null);

  const term = mode === 'term' && !!order?.paymentTermId;
  const payments = term || total === 0 ? [] : rowsToPayments(rows);
  const {remaining, change} = paymentBalance(term ? 0 : total, payments);
  const hasCash = !term && rows.some((row) => row.method.kind === 'cash');
  const cash = useCurrentCash(order?.storeId ?? null, hasCash);
  const cashClosed = hasCash && cash.isSuccess && !cash.data;
  const badDue = !term && rows.some((row) => row.method.generatesReceivable && !row.firstDueDate);
  const ready =
    !!order && (term || total === 0 || (rows.length > 0 && remaining === 0 && rows.every((row) => cents(parseDecimal(row.amount)) > 0))) && !badDue && !cashClosed;

  const add = (method: PaymentMethod) => {
    const key = `deliver-${++sequence}`;
    const firstDueDate = method.generatesReceivable ? addDays(30) : '';
    setRows((list) => [
      ...list,
      {key, method, amount: decimalText(fromCents(Math.max(remaining, 0))), received: '', installments: 1, authorizationCode: '', firstDueDate},
    ]);
    if (firstDueDate) setDueText((d) => ({...d, [key]: formatDate(firstDueDate)}));
    setChoosing(false);
  };
  const patch = (key: string, value: Partial<PaymentRow>) => setRows((list) => list.map((row) => (row.key === key ? {...row, ...value} : row)));

  const cacheOrder = useCacheServiceOrder();
  const deliver = useSubmit({
    mutationFn: () =>
      api.post<ServiceOrder>(`/service-orders/${id}/deliver`, {
        payments,
        ...(term ? {paymentTermId: order?.paymentTermId} : {}),
        signature,
      }),
    onSuccess: async (updated) => {
      await cacheOrder(updated);
      queryClient.invalidateQueries({queryKey: ['cash-sessions']});
      navigation.popTo('ServiceOrder', {id, code: updated.code, done: 'delivered'});
    },
  });

  if (!order) return <ActivityIndicator color={String(colors.primary)} style={{marginTop: sizes.l}} />;

  return (
    <Block>
      <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled" contentContainerStyle={{paddingBottom: sizes.xxl}}>
        <Block card row flex={0} paddingVertical={sizes.s + 2} marginBottom={sizes.sm}>
          {[
            [t('order.total'), total, undefined],
            [t('order.remaining'), remaining, remaining > 0 ? String(colors.danger) : undefined],
            [t('payment.change'), change, String(colors.success)],
          ].map(([label, value, color], index) => (
            <Block
              key={String(label)}
              align="center"
              paddingVertical={sizes.xs}
              style={index > 0 ? {borderLeftWidth: StyleSheet.hairlineWidth, borderLeftColor: String(colors.border)} : undefined}>
              <Text size={12} color={colors.muted}>
                {label}
              </Text>
              <Text p bold color={color as string | undefined} marginTop={2}>
                {formatMoney(fromCents(value as number))}
              </Text>
            </Block>
          ))}
        </Block>

        {total > 0 && order.paymentTermId ? (
          <Chips
            options={[
              {value: 'now', label: t('order.payNow')},
              {value: 'term', label: t('order.paymentTerm')},
            ]}
            value={mode}
            onChange={setMode}
          />
        ) : null}

        {cashClosed ? (
          <Block flex={0} marginVertical={sizes.s}>
            <Notice tone="warning" message={t('payment.cashClosed')} />
            {can('cash_sessions.open') ? (
              <Button gradient={gradients.secondary} onPress={() => navigation.navigate('OpenCash')}>
                <Text white semibold>
                  {t('payment.openCash')}
                </Text>
              </Button>
            ) : null}
          </Block>
        ) : null}

        {total > 0 && !term ? (
          <>
            {rows.map((row) => (
              <Block key={row.key} card flex={0} marginVertical={sizes.s}>
                <Block row flex={0} justify="space-between" align="center" marginBottom={sizes.xs}>
                  <Text p semibold>
                    {row.method.name}
                  </Text>
                  <Button flex={0} shadow={false} height={32} onPress={() => setRows((list) => list.filter((r) => r.key !== row.key))}>
                    <Text size={13} danger semibold>
                      {t('payment.remove')}
                    </Text>
                  </Button>
                </Block>
                <Input label={t('payment.amount')} value={row.amount} keyboardType="decimal-pad" marginBottom={sizes.s} onChangeText={(amount) => patch(row.key, {amount})} />
                {row.method.allowsChange ? (
                  <Input label={t('payment.received')} value={row.received} keyboardType="decimal-pad" marginBottom={sizes.s} onChangeText={(received) => patch(row.key, {received})} />
                ) : null}
                {row.method.maxInstallments > 1 ? (
                  <Chips
                    options={Array.from({length: row.method.maxInstallments}, (_, i) => ({value: String(i + 1), label: `${i + 1}x`}))}
                    value={String(row.installments)}
                    onChange={(value) => patch(row.key, {installments: Number(value)})}
                  />
                ) : null}
                {CARDS.includes(row.method.kind) ? (
                  <Input
                    label={t('payment.authorization')}
                    value={row.authorizationCode}
                    autoCapitalize="characters"
                    marginBottom={sizes.s}
                    onChangeText={(authorizationCode) => patch(row.key, {authorizationCode})}
                  />
                ) : null}
                {row.method.generatesReceivable ? (
                  <Input
                    label={t('payment.firstDue')}
                    value={dueText[row.key] ?? ''}
                    placeholder="dd/mm/aaaa"
                    keyboardType="numbers-and-punctuation"
                    danger={!row.firstDueDate}
                    onChangeText={(text) => {
                      setDueText((d) => ({...d, [row.key]: text}));
                      patch(row.key, {firstDueDate: parseDateText(text) ?? ''});
                    }}
                  />
                ) : null}
              </Block>
            ))}
            {methods.isError ? <Notice message={errorMessage(methods.error)} /> : null}
            <Button outlined primary marginTop={sizes.s} disabled={!methods.data} onPress={() => setChoosing(true)}>
              <Text primary bold>
                {t('payment.add')}
              </Text>
            </Button>
          </>
        ) : null}

        <Text p semibold marginTop={sizes.m} marginBottom={sizes.s}>
          {t('order.signature')}
        </Text>
        {signature ? (
          <Block card flex={0} align="center">
            <Image source={{uri: signature}} width={sizes.width - sizes.padding * 4} height={120} radius={0} resizeMode="contain" />
            <Text size={12} success semibold>
              {t('order.signatureDone')}
            </Text>
          </Block>
        ) : (
          <Text size={12} gray>
            {t('order.needsSignature')}
          </Text>
        )}
        <Button outlined secondary marginTop={sizes.s} onPress={() => setSigning(true)}>
          <Text secondary bold>
            {t('order.signHere')}
          </Text>
        </Button>
      </Block>

      <Block flex={0} color={colors.card} padding={sizes.padding} style={{borderTopWidth: 1, borderTopColor: String(colors.border)}}>
        <Notice message={deliver.isError ? errorMessage(deliver.error) : null} />
        <Button gradient={gradients.primary} disabled={!ready || deliver.isPending} style={{opacity: ready ? 1 : 0.5}} onPress={() => deliver.mutate()}>
          {deliver.isPending ? (
            <ActivityIndicator color={String(colors.white)} />
          ) : (
            <Text white bold transform="uppercase">
              {t('order.deliverButton')}
            </Text>
          )}
        </Button>
      </Block>

      <Modal visible={choosing} onRequestClose={() => setChoosing(false)}>
        <Text p white semibold marginBottom={sizes.sm}>
          {t('payment.choose')}
        </Text>
        <Block flex={0} style={{maxHeight: sizes.height * 0.5}} scroll>
          {(methods.data ?? []).map((method) => (
            <Button
              key={method.id}
              row
              shadow={false}
              justify="flex-start"
              paddingHorizontal={sizes.sm}
              radius={12}
              color="rgba(255,255,255,0.06)"
              marginBottom={sizes.s}
              onPress={() => add(method)}>
              <Text p semibold white>
                {method.name}
              </Text>
            </Button>
          ))}
        </Block>
      </Modal>

      <NativeModal visible={signing} animationType="slide" onRequestClose={() => setSigning(false)}>
        <Block safe color={colors.white}>
          <Block flex={0} padding={sizes.padding}>
            <Text p semibold>
              {t('order.signature')}
            </Text>
          </Block>
          <SignatureScreen
            ref={pad}
            onOK={(data) => {
              setSignature(data);
              setSigning(false);
            }}
            onEmpty={() => setSigning(false)}
            descriptionText={t('order.signHere')}
            clearText={t('order.clearSignature')}
            confirmText={t('order.save')}
            imageType="image/png"
            webStyle=".m-signature-pad--footer { margin: 0 16px 16px; } .m-signature-pad { box-shadow: none; border: none; }"
          />
          <Button flex={0} margin={sizes.padding} onPress={() => setSigning(false)}>
            <Text primary semibold>
              {t('order.back')}
            </Text>
          </Button>
        </Block>
      </NativeModal>
    </Block>
  );
}
