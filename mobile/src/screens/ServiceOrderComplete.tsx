/**
 * Concluir OS (07 §10.4.1): the diagnosis, the solution and the days of warranty, then POST
 * /service-orders/{id}/complete (service_orders.complete). The parts leave the stock there.
 */
import React, {useState} from 'react';
import {ActivityIndicator} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, errorMessage} from '../api/client';
import {useServiceOrder} from '../api/serviceOrders';
import type {ServiceOrder} from '../api/types';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import type {AppStackParams} from '../navigation/types';

export default function ServiceOrderComplete() {
  const {t} = useTranslation();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id} = useRoute<RouteProp<AppStackParams, 'ServiceOrderComplete'>>().params;
  const queryClient = useQueryClient();
  const order = useServiceOrder(id).data;

  const [form, setForm] = useState<{diagnosis: string; solution: string; warrantyDays: string} | null>(null);
  if (form === null && order) setForm({diagnosis: order.diagnosis ?? '', solution: order.solution ?? '', warrantyDays: String(order.warrantyDays)});

  const complete = useSubmit({
    mutationFn: () =>
      api.post<ServiceOrder>(`/service-orders/${id}/complete`, {
        diagnosis: form?.diagnosis.trim() || null,
        solution: form?.solution.trim() || null,
        warrantyDays: form?.warrantyDays.trim() ? Number(form.warrantyDays) : null,
      }),
    onSuccess: (updated) => {
      queryClient.setQueryData(['service-orders', 'one', id], updated);
      queryClient.invalidateQueries({queryKey: ['service-orders']});
      navigation.goBack();
    },
  });

  if (!form) return <ActivityIndicator color={String(colors.primary)} style={{marginTop: sizes.l}} />;
  const area = {multiline: true, numberOfLines: 4, style: {minHeight: 96, textAlignVertical: 'top' as const}, marginBottom: sizes.sm};
  return (
    <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled" contentContainerStyle={{paddingBottom: sizes.xxl}}>
      <Input label={t('order.diagnosis')} value={form.diagnosis} onChangeText={(diagnosis) => setForm({...form, diagnosis})} {...area} />
      <Input label={t('order.solution')} value={form.solution} onChangeText={(solution) => setForm({...form, solution})} {...area} />
      <Input
        label={t('order.warrantyDays')}
        value={form.warrantyDays}
        keyboardType="number-pad"
        marginBottom={sizes.m}
        onChangeText={(warrantyDays) => setForm({...form, warrantyDays: warrantyDays.replace(/[^0-9]/g, '')})}
      />
      <Notice message={complete.isError ? errorMessage(complete.error) : null} />
      <Button gradient={gradients.primary} disabled={complete.isPending} onPress={() => complete.mutate()}>
        {complete.isPending ? (
          <ActivityIndicator color={String(colors.white)} />
        ) : (
          <Text white bold transform="uppercase">
            {t('order.complete')}
          </Text>
        )}
      </Button>
    </Block>
  );
}
