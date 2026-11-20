/**
 * Venda concluída (07 §9.5, from the template's Extras.tsx layout of a message): the code, the
 * total and the change; Compartilhar comprovante makes the PDF of the receipt (expo-print) and
 * opens the share sheet (expo-sharing); Nova venda opens an empty cart. A quote (07 §9.6) shows
 * the same with its own title.
 */
import React from 'react';
import {ActivityIndicator, Share} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useMutation, useQuery} from '@tanstack/react-query';
import * as Print from 'expo-print';
import * as Sharing from 'expo-sharing';

import {Block, Button, Image, Text} from '../components';
import Notice from '../components/erp/Notice';
import {errorMessage} from '../api/client';
import {salePrint} from '../api/sales';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {formatMoney, toNumber} from '../shared/format';
import {receiptHtml} from '../shared/receipt';

export default function SaleDone() {
  const {t} = useTranslation();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id, quote, change} = useRoute<RouteProp<AppStackParams, 'SaleDone'>>().params;
  const print = useQuery({queryKey: ['sales-orders', id, 'print'], queryFn: () => salePrint(id)});
  const order = print.data?.order;

  const share = useMutation({
    mutationFn: async () => {
      if (!print.data) return;
      // 80 mm at 72 points per inch
      const {uri} = await Print.printToFileAsync({html: receiptHtml(print.data), width: 227});
      if (await Sharing.isAvailableAsync()) {
        await Sharing.shareAsync(uri, {mimeType: 'application/pdf', UTI: 'com.adobe.pdf', dialogTitle: t('saleDone.share')});
      } else {
        await Share.share({url: uri});
      }
    },
  });

  return (
    <Block safe padding={sizes.padding} justify="center">
      <Block card flex={0} align="center" padding={sizes.m}>
        <Block flex={0} align="center" justify="center" width={64} height={64} radius={32} gradient={gradients.success} marginBottom={sizes.sm}>
          <Image source={assets.check} color={colors.white} radius={0} />
        </Block>
        <Text h5 semibold center>
          {quote ? t('saleDone.quoteTitle') : t('saleDone.title')}
        </Text>
        {print.isPending ? <ActivityIndicator color={String(colors.primary)} /> : null}
        <Notice message={print.isError ? errorMessage(print.error) : null} />
        {order ? (
          <Block flex={0} align="center" marginTop={sizes.s}>
            <Text p gray>
              {quote ? t('saleDone.quoteNumber', {code: order.code}) : t('saleDone.number', {code: order.code})}
            </Text>
            <Text h3 semibold primary marginVertical={sizes.s}>
              {formatMoney(order.total)}
            </Text>
            {toNumber(change) > 0 ? (
              <Text p semibold success>
                {t('saleDone.change', {value: formatMoney(change)})}
              </Text>
            ) : null}
          </Block>
        ) : null}
      </Block>

      <Notice message={share.isError ? errorMessage(share.error, String((share.error as Error)?.message ?? '')) : null} />
      <Button gradient={gradients.primary} marginTop={sizes.m} disabled={!print.data || share.isPending} onPress={() => share.mutate()}>
        {share.isPending ? (
          <ActivityIndicator color={String(colors.white)} />
        ) : (
          <Text white bold transform="uppercase">
            {t('saleDone.share')}
          </Text>
        )}
      </Button>
      <Button outlined primary marginTop={sizes.s} onPress={() => navigation.reset({index: 1, routes: [{name: 'Home'}, {name: 'Cart'}]})}>
        <Text primary bold transform="uppercase">
          {t('saleDone.newSale')}
        </Text>
      </Button>
      <Button marginTop={sizes.s} onPress={() => navigation.reset({index: 0, routes: [{name: 'Home'}]})}>
        <Text primary semibold>
          {t('saleDone.home')}
        </Text>
      </Button>
    </Block>
  );
}
