/**
 * Venda concluída (07 §9.5, from the template's Extras.tsx layout of a message): the code, the
 * total and the change; Compartilhar comprovante makes the PDF of the receipt (expo-print) and
 * opens the share sheet (expo-sharing); Nova venda opens an empty cart. A quote (07 §9.6) shows
 * the same with its own title. A sale kept on the device (13 §4.1) shows its provisional code and
 * a receipt made here until the sync sends it; then the API's, with the final code. The user
 * with fiscal.issue sees the NFC-e of the sale (NfceCard, 13 §4.5); authorized, the receipt shared
 * is the DANFE NFC-e with the QR code. A sale kept with the NFC-e issued in contingência off-line
 * (13 §4.6) has its DANFE at once, "emitida em contingência", until the API's is authorized.
 */
import React from 'react';
import {ActivityIndicator} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useMutation, useQuery, useQueryClient} from '@tanstack/react-query';

import {Block, Button, Image, Text} from '../components';
import Notice from '../components/erp/Notice';
import NfceCard from '../components/erp/NfceCard';
import {errorMessage} from '../api/client';
import {signedPrint} from '../sync/signed';
import {salePrint} from '../api/sales';
import {useTheme, useTranslation} from '../hooks';
import {sharePdf} from '../lib/sharePdf';
import type {AppStackParams} from '../navigation/types';
import {formatDate, formatMoney, toNumber} from '../shared/format';
import {saleReceiptHtml} from '../shared/receipt';
import type {SalesPrint} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useSyncHandles} from '../sync/context';
import {contingencyNote, withContingency} from '../sync/contingency';
import {keepHeading, localPrint} from '../sync/sale';

export default function SaleDone() {
  const {t} = useTranslation();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {id, quote, change, local, nfce} = useRoute<RouteProp<AppStackParams, 'SaleDone'>>().params;
  const {db, engine} = useSyncHandles();
  const {company, can} = useAuth();
  const queryClient = useQueryClient();
  const print = useQuery({
    queryKey: ['sales-orders', id, 'print', local ? 'local' : 'api'],
    queryFn: async (): Promise<{data: SalesPrint; provisional: boolean}> => {
      if (db) {
        const saved = await signedPrint(db, id);
        if (saved) return {data: saved, provisional: !!(saved.order as {provisional?: boolean}).provisional};
      }
      if (local && db && engine) {
        const waiting = (await engine.items(0)).some((item) => item.entity_id === id);
        const kept = waiting ? await localPrint(db, id, {name: company?.tradeName ?? '', document: company?.cnpj ?? ''}) : null;
        if (kept) return {data: kept, provisional: true};
      }
      const data = await salePrint(id);
      // The heading of the receipts made offline later
      if (db) await keepHeading(db, data).catch(() => undefined);
      // The NFC-e issued here in contingência, until the API's is authorized: the DANFE printed
      return {data: db ? withContingency(data, await contingencyNote(db, id)) : data, provisional: false};
    },
    // Until the sync sends it: the final code shows up by itself
    refetchInterval: (query) => (query.state.data?.provisional ? 2_000 : false),
  });
  const order = print.data?.data.order;
  const provisional = print.data?.provisional ?? false;

  const share = useMutation({
    mutationFn: async () => {
      if (!print.data) return;
      // 80 mm at 72 points per inch
      // The background sync may have authorized or refused the document since this screen opened.
      const latest = db ? await signedPrint(db, id) : null;
      await sharePdf(await saleReceiptHtml(latest ?? print.data.data, print.data.provisional), t('saleDone.share'), {width: 227});
    },
  });

  return (
    <Block safe padding={sizes.padding} justify="center">
      <Block card flex={0} align="center" padding={sizes.m}>
        <Block flex={0} align="center" justify="center" width={68} height={68} radius={34} gradient={gradients.success} marginBottom={sizes.sm + 4}>
          <Image source={assets.check} color={colors.white} radius={0} width={26} height={20} />
        </Block>
        <Text h4 bold center>
          {quote ? t('saleDone.quoteTitle') : t('saleDone.title')}
        </Text>
        {print.isPending ? <ActivityIndicator color={String(colors.primary)} style={{marginTop: sizes.sm}} /> : null}
        <Notice message={print.isError ? errorMessage(print.error) : null} />
        {order ? (
          <Block flex={0} align="center" marginTop={sizes.s}>
            <Text size={14} gray>
              {quote ? t('saleDone.quoteNumber', {code: order.code}) : t('saleDone.number', {code: order.code})}
            </Text>
            <Text h2 bold primary marginVertical={sizes.s + 2}>
              {formatMoney(order.total)}
            </Text>
            {order.scheduleApplied && order.schedule?.map((part, i) => (
              <Text key={i} size={14}>{i + 1}ª · {formatDate(part.dueDate)} · {formatMoney(part.amount)}</Text>
            ))}
            {provisional ? (
              <Text size={12} gray center marginBottom={sizes.s}>
                {t('saleDone.provisional')}
              </Text>
            ) : null}
            {toNumber(change) > 0 ? (
              <Block
                flex={0}
                radius={999}
                paddingHorizontal={sizes.sm}
                paddingVertical={4}
                color={`${String(colors.success)}1A`}
                style={{borderWidth: 1, borderColor: `${String(colors.success)}38`}}>
                <Text size={14} semibold success>
                  {t('saleDone.change', {value: formatMoney(change)})}
                </Text>
              </Block>
            ) : null}
          </Block>
        ) : null}
      </Block>

      {!quote && can('fiscal.issue') ? (
        <NfceCard
          saleId={id}
          local={!!local}
          provisional={print.isPending || provisional}
          auto={!!nfce}
          onAuthorized={() => queryClient.invalidateQueries({queryKey: ['sales-orders', id, 'print']})}
        />
      ) : null}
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
      <Button shadow={false} marginTop={sizes.s} onPress={() => navigation.reset({index: 0, routes: [{name: 'Home'}]})}>
        <Text primary semibold>
          {t('saleDone.home')}
        </Text>
      </Button>
    </Block>
  );
}
