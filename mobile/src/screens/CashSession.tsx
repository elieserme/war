/**
 * Caixa (07 §4, as the web's cash page): the operator's open session in the store, with its
 * totals (GET /cash-sessions/{id}/summary), the sangria and the suprimento, and the closing with
 * the amount counted. Without an open session, it offers to open one. Online only: a cash
 * movement and the closing go straight to the API.
 */
import React, {useState} from 'react';
import {ActivityIndicator, Alert} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQuery, useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Text} from '../components';
import ChoiceItem from '../components/erp/ChoiceItem';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {useCurrentCash} from '../api/sales';
import type {CashSummary} from '../api/sessions';
import type {AppStackParams} from '../navigation/types';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {formatDateTime, formatMoney, parseDecimal} from '../shared/format';

type Mode = 'withdrawal' | 'supply' | 'close';

function Line({label, value, bold}: {label: string; value: string; bold?: boolean}) {
  const {sizes} = useTheme();
  return (
    <Block row flex={0} justify="space-between" marginBottom={sizes.xs}>
      <Text semibold={bold}>{label}</Text>
      <Text semibold={bold}>{formatMoney(value)}</Text>
    </Block>
  );
}

export default function CashSession() {
  const {t} = useTranslation();
  const {can, company} = useAuth();
  const {storeId} = useStore();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const queryClient = useQueryClient();
  const current = useCurrentCash(storeId);
  const session = current.data ?? null;
  const summary = useQuery({
    queryKey: ['cash-sessions', company?.id, 'summary', session?.id],
    enabled: !!session?.id,
    queryFn: ({signal}) => api.get<CashSummary>(`/cash-sessions/${session!.id}/summary`, undefined, {signal}),
  });
  const [mode, setMode] = useState<Mode>('withdrawal');
  const [amount, setAmount] = useState('');
  const [note, setNote] = useState('');

  const refresh = () => queryClient.invalidateQueries({queryKey: ['cash-sessions']});
  const value = parseDecimal(amount);
  const submit = useSubmit({
    mutationFn: () =>
      mode === 'close'
        ? api.post(`/cash-sessions/${session!.id}/close`, {closingAmountDeclared: value ?? '0', notes: note.trim() || undefined})
        : api.post(`/cash-sessions/${session!.id}/${mode}`, {amount: value, description: note.trim() || (mode === 'withdrawal' ? t('cash.withdrawal') : t('cash.supply'))}),
    onSuccess: () => {
      setAmount('');
      setNote('');
      refresh();
      if (mode === 'close') navigation.goBack();
    },
  });

  const confirmClose = () => {
    const pending = summary.data?.pendingDevices.reduce((sum, device) => sum + device.pending, 0) ?? 0;
    Alert.alert(t('cash.close'), pending > 0 ? t('cash.pendingWarning', {count: pending}) : t('cash.closeConfirm', {amount: formatMoney(value ?? '0')}), [
      {text: t('common.cancel'), style: 'cancel'},
      {text: t('cash.close'), style: 'destructive', onPress: () => submit.mutate()},
    ]);
  };

  if (current.isPending) return <ActivityIndicator style={{marginTop: sizes.l}} color={String(colors.primary)} />;
  if (current.isError) {
    return (
      <Block padding={sizes.padding}>
        <Notice message={errorMessage(current.error)} />
      </Block>
    );
  }
  if (!session) {
    return (
      <Block padding={sizes.padding}>
        <Text marginBottom={sizes.sm}>{t('cash.none')}</Text>
        {can('cash_sessions.open') ? (
          <Button gradient={gradients.primary} onPress={() => navigation.navigate('OpenCash')}>
            <Text white bold transform="uppercase">
              {t('cash.open')}
            </Text>
          </Button>
        ) : (
          <Notice tone="warning" message={t('cash.noPermission')} />
        )}
      </Block>
    );
  }

  const data = summary.data;
  const canClose = can('cash_sessions.close');
  const modes: Mode[] = canClose ? ['withdrawal', 'supply', 'close'] : ['withdrawal', 'supply'];
  const ready = mode === 'close' ? summary.isSuccess && value !== null : value !== null && Number(value) > 0;
  return (
    <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled">
      <Text gray marginBottom={sizes.sm}>
        {t('cash.openedAt', {when: formatDateTime(session.openedAt)})}
      </Text>
      <Notice message={summary.isError ? errorMessage(summary.error) : submit.isError ? errorMessage(submit.error) : null} />
      {data ? (
        <Block flex={0} card marginBottom={sizes.m}>
          <Line label={t('cash.opening')} value={data.openingAmount} />
          <Line label={t('cash.cashSales')} value={data.cashSales} />
          <Line label={t('cash.refunds')} value={`-${data.refunds}`} />
          <Line label={t('cash.supplies')} value={data.supplies} />
          <Line label={t('cash.withdrawals')} value={`-${data.withdrawals}`} />
          <Line label={t('cash.expected')} value={data.expected} bold />
          {data.methods
            .filter((method) => method.kind !== 'cash')
            .map((method) => (
              <Line key={JSON.stringify([method.paymentMethodId, method.kind, method.name])} label={method.name} value={method.amount} />
            ))}
        </Block>
      ) : (
        <ActivityIndicator style={{marginBottom: sizes.m}} color={String(colors.primary)} />
      )}
      <Block flex={0} marginBottom={sizes.sm}>
        {modes.map((item) => (
          <ChoiceItem key={item} title={t(`cash.${item}`)} current={item === mode} onPress={() => setMode(item)} />
        ))}
      </Block>
      <Input
        label={mode === 'close' ? t('cash.counted') : t('cash.amount')}
        value={amount}
        placeholder="0,00"
        keyboardType="decimal-pad"
        marginBottom={sizes.sm}
        onChangeText={setAmount}
      />
      <Input label={mode === 'close' ? t('cash.notes') : t('cash.description')} value={note} marginBottom={sizes.m} onChangeText={setNote} />
      <Button
        gradient={mode === 'close' ? gradients.secondary : gradients.primary}
        disabled={!ready || submit.isPending}
        style={{opacity: ready ? 1 : 0.5}}
        onPress={() => (mode === 'close' ? confirmClose() : submit.mutate())}>
        {submit.isPending ? (
          <ActivityIndicator color={String(colors.white)} />
        ) : (
          <Text white bold transform="uppercase">
            {t(`cash.${mode}`)}
          </Text>
        )}
      </Button>
    </Block>
  );
}
