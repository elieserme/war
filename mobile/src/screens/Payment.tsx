/**
 * Pagamento (07 §9.3, from the template's Booking.tsx): the methods of the PDV in a Modal, one or
 * more payments up to the total, what is left, the change of the cash, the installments of the
 * credit card, the authorization code of a card and the first due date of the crediário (which
 * needs a customer). Paying in cash needs the cash of the store open. Concluir sends the sale with
 * complete: true (07 §9.4); a 409 insufficient_stock goes back to the cart showing the lines.
 * Without connection, who has sales.offline concludes it on the device (13 §4.1): kept with a
 * provisional code and sent by the sync; the same when the connection drops while sending.
 * With "Emitir a NFC-e de cada venda" on (Configurações, fiscal.issue), the NFC-e goes with the sale
 * (11 §14, 13 §4.5): asked by Venda concluída for a sale sent, or in the outbox behind a sale kept.
 * A sale kept with the certificate A1 on the phone has its NFC-e issued here in contingência
 * off-line (13 §4.6): the number of the series of the device, the key and the QR code signed.
 */
import React, {useState} from 'react';
import {ActivityIndicator, StyleSheet} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQuery, useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Modal, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, ApiError, errorMessage, NetworkError} from '../api/client';
import {applySchedule, creditIndex, offerSchedule} from '../api/payment-plan';
import type {SalesOrderInput} from '../api/sales-order';
import {useCurrentCash, usePaymentMethods, useServerTotals} from '../api/sales';
import type {PaymentMethod, SalesOrder} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {useStore} from '../hooks/useStore';
import {useOfflineWriter} from '../hooks/useSync';
import * as Crypto from 'expo-crypto';
import {useOffline, useSyncHandles} from '../sync/context';
import {TerminalError} from '../sync/nfceXml';
import {CertificateError} from '../shared/certificate';
import {terminal} from '../sync/signed';
import {issueDay, localSchedule, localTerms, type LocalTerm} from '../sync/paymentPlan';
import {recordSale} from '../sync/sale';
import {nfceAuto} from '../lib/nfcePreference';
import {contingencyTools} from '../lib/certificate';
import {unready} from '../sync/contingency';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {resendId} from '../lib/resendId';
import type {AppStackParams} from '../navigation/types';
import {addDays, cents, decimalText, formatDate, formatMoney, fromCents, parseDateText, parseDecimal} from '../shared/format';
import {cartToBody, cartTotals, paymentBalance, rowsToPayments, shortLines, type PaymentRow} from '../shared/sale';

const CARDS = ['credit_card', 'debit_card'];
let sequence = 0;

export default function Payment() {
  const {company, user} = useAuth();
  const {storeId} = useStore();
  return <PaymentForm key={[company?.id, user?.id, storeId].join('/')} />;
}

function PaymentForm() {
  const {t} = useTranslation();
  const {can, user, company} = useAuth();
  const {db} = useSyncHandles();
  const writer = useOfflineWriter('sales.offline');
  const {storeId} = useStore();
  const {cart, clear} = useCart();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const queryClient = useQueryClient();

  const autoNfce = useQuery({queryKey: ['nfce-auto'], queryFn: nfceAuto});
  const nfce = can('fiscal.issue') && autoNfce.data === true;

  const methods = usePaymentMethods();
  const [term, setTerm] = useState('');
  const [accepted, setAccepted] = useState('');
  const [retry, setRetry] = useState<SalesOrderInput | null>(null);
  const {server, error: calcError, calculating} = useServerTotals(cart, storeId, term);
  const disconnected = useOffline();
  const total = server && !(disconnected && term) ? cents(server.total) : cartTotals(cart).total;

  const [rows, setRows] = useState<PaymentRow[]>([]);
  // The due date as typed (dd/mm/aaaa), by row
  const [dueText, setDueText] = useState<Record<string, string>>({});
  const [choosing, setChoosing] = useState(false);

  const payments = rowsToPayments(rows);
  const {remaining, change} = paymentBalance(total, payments);
  const hasCash = rows.some((row) => row.method.kind === 'cash');
  const cash = useCurrentCash(storeId, hasCash);
  const cashClosed = hasCash && cash.isSuccess && !cash.data;
  const index = creditIndex(rows.map(row => row.method));
  const needsCustomer = !cart.customer && rows.find(row => row.method.generatesReceivable || ['store_credit', 'bank_slip'].includes(row.method.kind));
  const offline = calcError instanceof NetworkError || (disconnected && !server && !calcError);
  const offlineSale = offline && !!writer;
  const localMode = disconnected || offline;
  const fiscalPlan = useQuery({
    queryKey: ['nfce-plan', company?.id, storeId],
    enabled: nfce && !!writer && can('fiscal.read'),
    networkMode: 'always',
    queryFn: async () => !!writer && !!(await terminal(writer.db)),
  });
  const allowTerms = index >= 0 && !!cart.customer && (!nfce || (!!writer && can('fiscal.read') && fiscalPlan.data === true)) && (!can('fiscal.issue') || autoNfce.isSuccess) &&
    (!localMode || !!writer) && can('payment_terms.read');
  const terms = useQuery({
    queryKey: ['payment-terms', company?.id, 'checkout', localMode ? 'local' : 'api'],
    enabled: allowTerms,
    networkMode: 'always',
    queryFn: () => localMode && writer ? localTerms(writer.db) : api.get<LocalTerm[]>('/payment-terms', {active: true, size: 200}),
  });
  const selected = terms.data?.find(item => item.id === term && item.active);
  const offer = !selected || !allowTerms || remaining !== 0 ? null : localMode ?
    localSchedule(selected, payments[index].amount, rows[index].method.maxInstallments, issueDay(new Date())) :
    server?.schedule?.[0]?.paymentTermId === term ? offerSchedule(server, payments[index].amount, rows[index].method.maxInstallments) : null;
  const review = offer ? JSON.stringify([localMode, payments, offer]) : '';
  const applied = offer && accepted === review ? offer : null;
  const badDue = rows.some((row, i) => !(applied && i === index) && row.method.generatesReceivable && !row.firstDueDate);
  // Why the NFC-e of a sale kept waits for the connection (no certificate, the PDV not registered)
  const contingencyGap = useQuery({
    queryKey: ['nfce-contingency', 'unready'],
    queryFn: async () => await terminal(writer!.db) ? null : unready(writer!.db, new Date()),
    enabled: offlineSale && nfce,
  });
  const ready = !!retry || (
    (!term || !!applied) &&
    (!can('fiscal.issue') || autoNfce.isSuccess) &&
    rows.length > 0 &&
    remaining === 0 &&
    !needsCustomer &&
    !badDue &&
    !cashClosed &&
    (!offline || offlineSale) &&
    rows.every((row) => cents(parseDecimal(row.amount)) > 0));

  const add = (method: PaymentMethod) => {
    const key = `pay-${++sequence}`;
    const firstDueDate = method.generatesReceivable ? addDays(30) : '';
    setRows((list) => [
      ...list,
      {key, method, amount: decimalText(fromCents(Math.max(remaining, 0))), received: '', installments: 1, authorizationCode: '', firstDueDate},
    ]);
    if (firstDueDate) setDueText((d) => ({...d, [key]: formatDate(firstDueDate)}));
    setChoosing(false);
  };
  const patch = (key: string, value: Partial<PaymentRow>) => setRows((list) => list.map((row) => (row.key === key ? {...row, ...value} : row)));

  const [saleId] = useState(resendId);
  const finish = useSubmit({
    mutationFn: async (): Promise<{order: SalesOrder; local: boolean}> => {
      if (retry) return {order: await api.post<SalesOrder>('/sales-orders', retry), local: false};
      if (term) {
        if (!applied || !allowTerms) throw new TerminalError('Confira novamente o parcelamento.');
        const planned = {...cartToBody(cart, storeId as string), complete: true,
          conditions: {paymentTermId: term, deliveryDate: null}, payments: applySchedule(payments, index, applied)};
        const request = {...planned, id: saleId.of(planned)};
        if (localMode || nfce) {
          if (nfce && !localMode && (calculating || calcError)) throw calcError ?? new TerminalError('Aguarde o cálculo da venda.');
          if (!writer || !user) throw new NetworkError();
          const order = await recordSale(writer.db, writer.engine, {
            id: request.id, cart, storeId: request.storeId, sellerId: user.id, payments: planned.payments,
            deviceNumber: writer.deviceNumber, now: new Date(), nfce,
            signed: nfce ? {offline: localMode, random: bytes => Crypto.getRandomValues(bytes)} : undefined,
          });
          writer.wake();
          return {order, local: true};
        }
        setRetry(request);
        return {order: await api.post<SalesOrder>('/sales-orders', request), local: false};
      }
      // The id of the app: a sale sent again (the answer lost) is the same sale
      const body = {...cartToBody(cart, storeId as string), payments, complete: true};
      const id = saleId.of(body);
      if (nfce && !db) throw new TerminalError('Aguarde a abertura da base fiscal.');
      const signed = nfce && db ? await terminal(db) : null;
      if (signed && !offlineSale && (calculating || calcError)) throw calcError ?? new TerminalError('Aguarde o cálculo da venda.');
      if (signed && (!writer || !can('fiscal.read'))) throw new TerminalError('Confira a sincronização, fiscal.read e sales.offline.');
      if (!signed && !offlineSale) {
        try {
          return {order: await api.post<SalesOrder>('/sales-orders', {...body, id}), local: false};
        } catch (error) {
          if (!(error instanceof NetworkError) || !writer || !user) throw error;
        }
      }
      if (!writer || !user) throw new NetworkError();
      const now = new Date();
      // The NFC-e in contingência off-line, when the phone keeps the certificate
      const contingency = nfce && !signed ? await contingencyTools(writer.db, now) : null;
      const order = await recordSale(writer.db, writer.engine, {
        id,
        cart,
        storeId: storeId as string,
        sellerId: user.id,
        payments,
        deviceNumber: writer.deviceNumber,
        now,
        nfce,
        contingency: contingency ?? undefined,
        signed: signed ? {offline: offlineSale, random: bytes => Crypto.getRandomValues(bytes)} : undefined,
      });
      writer.wake();
      return {order, local: true};
    },
    onSuccess: ({order, local}) => {
      saleId.clear();
      clear();
      queryClient.invalidateQueries({queryKey: ['sales-orders']});
      queryClient.invalidateQueries({queryKey: ['cash-sessions']});
      queryClient.invalidateQueries({queryKey: ['availability']});
      queryClient.invalidateQueries({queryKey: ['product']});
      navigation.reset({index: 1, routes: [{name: 'Home'}, {name: 'SaleDone', params: {id: order.id, change: order.changeAmount, local, nfce}}]});
    },
    onError: (error) => {
      if (term && error instanceof TerminalError) {
        setAccepted('');
        queryClient.invalidateQueries({queryKey: ['payment-terms']});
      }
      if (error instanceof ApiError && error.status >= 400 && error.status < 500 && error.status !== 408) {
        setRetry(null);
        if (error.code === 'payment_schedule_changed') {
          setAccepted('');
          queryClient.invalidateQueries({queryKey: ['sales-orders']});
        }
      }
      if (error instanceof ApiError && error.code === 'insufficient_stock') {
        navigation.popTo('Cart', {short: shortLines(error.problem.errors, cart.lines)});
      } else if (error instanceof ApiError && error.code === 'cash_session_required') {
        queryClient.invalidateQueries({queryKey: ['cash-sessions']});
      }
    },
  });

  const summary = (label: string, value: number, color?: string, divider = false) => (
    <Block
      align="center"
      paddingVertical={sizes.xs}
      style={divider ? {borderLeftWidth: StyleSheet.hairlineWidth, borderLeftColor: String(colors.border)} : undefined}>
      <Text size={12} color={colors.muted}>
        {label}
      </Text>
      <Text p bold color={color} marginTop={2}>
        {formatMoney(fromCents(value))}
      </Text>
    </Block>
  );

  if (retry) return (
    <Block padding={sizes.padding}>
      <Notice tone="warning" message={finish.isPending ? 'Enviando venda…' :
        'Resposta incerta. Repita a mesma venda online. Se sair, confira o histórico antes de registrar outra. Operação ' + retry.id} />
      <Button gradient={gradients.primary} disabled={finish.isPending} onPress={() => finish.mutate()}>
        <Text white bold>Repetir venda</Text>
      </Button>
    </Block>
  );

  return (
    <Block>
      <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled" contentContainerStyle={{paddingBottom: sizes.xxl}}>
        <Block card row flex={0} paddingVertical={sizes.s + 2} marginBottom={sizes.sm}>
          {summary(t('payment.total'), total)}
          {summary(t('payment.remaining'), remaining, remaining > 0 ? String(colors.danger) : remaining < 0 ? String(colors.warning) : undefined, true)}
          {summary(t('payment.change'), change, String(colors.success), true)}
        </Block>

        {offline ? <Notice tone="warning" message={offlineSale ? t('cart.offlineSale') : t('cart.offline')} /> : null}
        {offlineSale && nfce && contingencyGap.data ? <Notice tone="warning" message={t('payment.nfceLater', {reason: contingencyGap.data})} /> : null}
        {needsCustomer ? <Notice tone="warning" message={t('payment.needsCustomer', {method: needsCustomer.method.name})} /> : null}
        {cashClosed ? (
          <Block flex={0} marginBottom={sizes.sm}>
            <Notice tone="warning" message={t('payment.cashClosed')} />
            {can('cash_sessions.open') ? (
              <Button gradient={gradients.secondary} onPress={() => navigation.navigate('OpenCash')}>
                <Text white semibold>
                  {t('payment.openCash')}
                </Text>
              </Button>
            ) : (
              <Text size={12} gray>
                {t('cash.noPermission')}
              </Text>
            )}
          </Block>
        ) : null}

        {rows.map((row) => (
          <Block key={row.key} card flex={0} marginBottom={sizes.sm}>
            <Block row flex={0} justify="space-between" align="center" marginBottom={sizes.s}>
              <Text p semibold>
                {row.method.name}
              </Text>
              <Button flex={0} shadow={false} height={32} onPress={() => setRows((list) => list.filter((r) => r.key !== row.key))}>
                <Text size={13} danger semibold>
                  {t('payment.remove')}
                </Text>
              </Button>
            </Block>
            <Input
              label={t('payment.amount')}
              value={row.amount}
              keyboardType="decimal-pad"
              marginBottom={sizes.s}
              onChangeText={(amount) => patch(row.key, {amount})}
            />
            {row.method.allowsChange ? (
              <Input
                label={t('payment.received')}
                value={row.received}
                keyboardType="decimal-pad"
                marginBottom={sizes.s}
                onChangeText={(received) => patch(row.key, {received})}
              />
            ) : null}
            {row.method.maxInstallments > 1 && !(applied && rows[index] === row) ? (
              <Block row flex={0} align="center" justify="space-between" marginBottom={sizes.s}>
                <Text size={13} semibold>{t('payment.installments')}</Text>
                <Block row flex={0} align="center">
                  <Button
                    flex={0}
                    shadow={false}
                    width={36}
                    height={36}
                    radius={10}
                    color={colors.surface}
                    style={{borderWidth: 1, borderColor: String(colors.border)}}
                    onPress={() => patch(row.key, {installments: Math.max(1, row.installments - 1)})}
                    accessibilityLabel="−1">
                    <Text h5 primary>
                      −
                    </Text>
                  </Button>
                  <Text p semibold marginHorizontal={sizes.s + 2}>
                    {row.installments}x {formatMoney(fromCents(Math.round(cents(parseDecimal(row.amount)) / row.installments)))}
                  </Text>
                  <Button
                    flex={0}
                    shadow={false}
                    width={36}
                    height={36}
                    radius={10}
                    color={colors.surface}
                    style={{borderWidth: 1, borderColor: String(colors.border)}}
                    onPress={() => patch(row.key, {installments: Math.min(row.method.maxInstallments, row.installments + 1)})}
                    accessibilityLabel="+1">
                    <Text h5 primary>
                      +
                    </Text>
                  </Button>
                </Block>
              </Block>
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
            {row.method.generatesReceivable && !(applied && rows[index] === row) ? (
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

        {allowTerms && terms.data?.length ? (
          <Block card flex={0} marginBottom={sizes.sm}>
            <Text semibold>{localMode ? 'Condição sincronizada no aparelho' : 'Condição de pagamento online'}</Text>
            {terms.data.filter(item => item.active).map(item => (
              <Button key={item.id} outlined primary onPress={() => {setTerm(item.id); setAccepted('');}}>
                <Text primary>{item.name}</Text>
              </Button>
            ))}
          </Block>
        ) : null}
        {term ? (
          <Block card flex={0} marginBottom={sizes.sm}>
            {offer ? (
              <>
                <Text semibold>{offer[0].name} · {formatMoney(payments[index].amount)}</Text>
                {offer.map((part, i) => <Text key={i}>{formatDate(part.dueDate)} · {formatMoney(part.amount)}</Text>)}
                <Button outlined primary onPress={() => setAccepted(applied ? '' : review)}>
                  <Text primary>{applied ? 'Desmarcar condição' : 'Aplicar condição'}</Text>
                </Button>
              </>
            ) : <Notice tone="warning" message={calculating && !localMode ? 'Calculando parcelas…' :
              'Confira a conexão, o cliente, o total e o limite de parcelas. Use apenas um crediário ou boleto.'} />}
            <Button onPress={() => {setTerm(''); setAccepted('');}}><Text primary>Remover condição</Text></Button>
          </Block>
        ) : null}
        {methods.isError ? <Notice message={errorMessage(methods.error)} /> : null}
        <Button outlined primary disabled={!methods.data} onPress={() => setChoosing(true)}>
          {methods.isPending ? (
            <ActivityIndicator color={String(colors.primary)} />
          ) : (
            <Text primary bold>
              {t('payment.add')}
            </Text>
          )}
        </Button>
      </Block>

      <Block flex={0} color={colors.card} padding={sizes.padding} style={{borderTopWidth: 1, borderTopColor: String(colors.border)}}>
        <Notice message={finish.error instanceof TerminalError || finish.error instanceof CertificateError
          ? finish.error.message : finish.isError ? errorMessage(finish.error) : null} />
        <Button gradient={gradients.primary} disabled={!ready || finish.isPending} style={{opacity: ready ? 1 : 0.5}} onPress={() => finish.mutate()}>
          {finish.isPending ? (
            <ActivityIndicator color={String(colors.white)} />
          ) : (
            <Text white bold transform="uppercase">
              {t('payment.finish')}
            </Text>
          )}
        </Button>
      </Block>

      <Modal visible={choosing} onRequestClose={() => setChoosing(false)}>
        <Text p white semibold marginBottom={sizes.sm}>
          {t('payment.choose')}
        </Text>
        {methods.data?.length === 0 ? (
          <Text white marginBottom={sizes.m}>
            {t('payment.noMethods')}
          </Text>
        ) : null}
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
    </Block>
  );
}
