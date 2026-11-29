/**
 * Abrir caixa (07 §9.3, as the web's OpenCashDialog): the cash account of the store and the
 * opening change. Opened, it goes back to the payment.
 */
import React, {useState} from 'react';
import {ActivityIndicator} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import {useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Text} from '../components';
import ChoiceItem from '../components/erp/ChoiceItem';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {useCashAccounts} from '../api/sales';
import type {CashSession} from '../api/types';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import {parseDecimal} from '../shared/format';

export default function OpenCash() {
  const {t} = useTranslation();
  const {storeId} = useStore();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation();
  const queryClient = useQueryClient();
  const accounts = useCashAccounts(storeId);
  const [picked, setPicked] = useState<string | null>(null);
  const [amount, setAmount] = useState('');
  const accountId = picked ?? accounts.data?.[0]?.id ?? null;

  const open = useSubmit({
    mutationFn: () => api.post<CashSession>('/cash-sessions/open', {storeId, financialAccountId: accountId, openingAmount: parseDecimal(amount) ?? '0'}),
    onSuccess: () => {
      queryClient.invalidateQueries({queryKey: ['cash-sessions']});
      navigation.goBack();
    },
  });

  return (
    <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled">
      <Text marginBottom={sizes.sm}>{t('cash.intro')}</Text>
      <Notice message={accounts.isError ? errorMessage(accounts.error) : open.isError ? errorMessage(open.error) : null} />
      {accounts.isPending ? <ActivityIndicator color={String(colors.primary)} /> : null}
      {accounts.data?.length === 0 ? <Notice tone="warning" message={t('cash.noAccount')} /> : null}
      {(accounts.data?.length ?? 0) > 1 ? (
        <Block flex={0} marginBottom={sizes.sm}>
          <Text semibold marginBottom={sizes.xs}>
            {t('cash.account')}
          </Text>
          {accounts.data?.map((account) => (
            <ChoiceItem key={account.id} title={account.name} current={account.id === accountId} onPress={() => setPicked(account.id)} />
          ))}
        </Block>
      ) : null}
      <Input label={t('cash.opening')} value={amount} placeholder="0,00" keyboardType="decimal-pad" marginBottom={sizes.m} onChangeText={setAmount} />
      <Button gradient={gradients.primary} disabled={!accountId || open.isPending} style={{opacity: accountId ? 1 : 0.5}} onPress={() => open.mutate()}>
        {open.isPending ? (
          <ActivityIndicator color={String(colors.white)} />
        ) : (
          <Text white bold transform="uppercase">
            {t('cash.open')}
          </Text>
        )}
      </Button>
    </Block>
  );
}
