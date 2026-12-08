/**
 * Cliente da venda (07 §9.2): consumidor final (the default) or a customer found by name, CPF/CNPJ
 * or phone (partners.read). For a service order (returnTo) the customer is required and goes back
 * to it; the quick register takes the name, the CPF/CNPJ and the mobile
 * (POST /partners, with partners.create) and puts the new customer in the sale.
 */
import React, {useMemo, useState} from 'react';
import {ActivityIndicator, FlatList} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueryClient} from '@tanstack/react-query';

import {Block, Button, Input, Text} from '../components';
import Notice from '../components/erp/Notice';
import {api, errorMessage, NetworkError} from '../api/client';
import {useCustomers} from '../api/sales';
import type {Partner} from '../api/types';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {useDebounced} from '../hooks/useDebounced';
import {useTheme, useTranslation} from '../hooks';
import {useSubmit} from '../hooks/useSubmit';
import type {AppStackParams} from '../navigation/types';
import {formatDocument, formatPhone} from '../shared/format';
import {customerOf, personTypeOf, type CartCustomer} from '../shared/sale';
import {useOfflineWriter} from '../hooks/useSync';
import {recordCustomer} from '../sync/partner';
import {uuid7} from '../sync/uuid7';

const onlyDigits = (text: string) => text.replace(/[^0-9]/g, '');

export default function CustomerPicker() {
  const {t} = useTranslation();
  const {can} = useAuth();
  const {update} = useCart();
  const {colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const returnTo = useRoute<RouteProp<AppStackParams, 'CustomerPicker'>>().params?.returnTo;
  const queryClient = useQueryClient();
  const salesWriter = useOfflineWriter('sales.offline');
  const ordersWriter = useOfflineWriter('service_orders.offline');

  const [text, setText] = useState('');
  const q = useDebounced(text.trim());
  const search = useCustomers(q);
  const partners = useMemo(() => search.data?.pages.flatMap((page) => page.rows) ?? [], [search.data]);

  const [creating, setCreating] = useState(false);
  const [form, setForm] = useState({name: '', document: '', mobile: ''});

  const choose = (customer: CartCustomer | null) => {
    if (returnTo) {
      if (customer) navigation.popTo(returnTo, {customer: {id: customer.id, name: customer.name}}, {merge: true});
      return;
    }
    update((cart) => ({...cart, customer}));
    navigation.goBack();
  };

  const create = useSubmit({
    mutationFn: async () => {
      // The id of the app: sent again, the same customer (12 §3.4)
      const customer = {
        id: uuid7(),
        personType: personTypeOf(form.document) as 'individual' | 'company',
        name: form.name.trim(),
        document: onlyDigits(form.document) || null,
        mobile: onlyDigits(form.mobile) || null,
      };
      try {
        return await api.post<Partner>('/partners', {...customer, isCustomer: true});
      } catch (error) {
        // Without connection, kept here and sent before the sale or the order (13 §4.1)
        const writer = salesWriter ?? ordersWriter;
        if (!(error instanceof NetworkError) || !writer) throw error;
        const partner = await recordCustomer(writer.db, writer.engine, customer);
        writer.wake();
        return partner;
      }
    },
    onSuccess: (partner) => {
      queryClient.invalidateQueries({queryKey: ['partners']});
      choose(customerOf(partner));
    },
  });

  if (creating) {
    return (
      <Block scroll padding={sizes.padding} keyboardShouldPersistTaps="handled">
        <Notice message={create.isError ? errorMessage(create.error) : null} />
        <Input
          label={t('customer.name')}
          value={form.name}
          autoFocus
          autoCapitalize="words"
          marginBottom={sizes.sm}
          onChangeText={(name) => setForm((f) => ({...f, name}))}
        />
        <Input
          label={t('customer.document')}
          value={form.document}
          keyboardType="number-pad"
          marginBottom={sizes.sm}
          onChangeText={(document) => setForm((f) => ({...f, document}))}
        />
        <Input
          label={t('customer.mobile')}
          value={form.mobile}
          keyboardType="phone-pad"
          marginBottom={sizes.m}
          onChangeText={(mobile) => setForm((f) => ({...f, mobile}))}
        />
        <Button
          gradient={gradients.primary}
          disabled={!form.name.trim() || create.isPending}
          style={{opacity: form.name.trim() ? 1 : 0.5}}
          onPress={() => create.mutate()}>
          {create.isPending ? (
            <ActivityIndicator color={String(colors.white)} />
          ) : (
            <Text white bold transform="uppercase">
              {t('customer.save')}
            </Text>
          )}
        </Button>
        <Button shadow={false} marginTop={sizes.s} onPress={() => setCreating(false)}>
          <Text primary semibold>
            {t('cart.cancel')}
          </Text>
        </Button>
      </Block>
    );
  }

  return (
    <Block>
      <Block flex={0} color={colors.card} padding={sizes.padding} paddingBottom={sizes.sm} style={{borderBottomWidth: 1, borderBottomColor: String(colors.border)}}>
        <Input search value={text} placeholder={t('customer.search')} onChangeText={setText} autoCorrect={false} />
        <Block row flex={0} marginTop={sizes.s + 2}>
          {returnTo ? null : (
            <Button flex={1} gray marginRight={can('partners.create') ? sizes.s : 0} onPress={() => choose(null)}>
              <Text white semibold>
                {t('customer.finalConsumer')}
              </Text>
            </Button>
          )}
          {can('partners.create') ? (
            <Button flex={1} gradient={gradients.primary} onPress={() => setCreating(true)}>
              <Text white semibold>
                {t('customer.new')}
              </Text>
            </Button>
          ) : null}
        </Block>
      </Block>
      {can('partners.read') ? (
        <FlatList
          data={partners}
          keyExtractor={(partner) => partner.id}
          keyboardShouldPersistTaps="handled"
          contentContainerStyle={{padding: sizes.padding}}
          onEndReachedThreshold={0.4}
          onEndReached={() => search.hasNextPage && !search.isFetchingNextPage && search.fetchNextPage()}
          renderItem={({item}) => (
            <Block card flex={0} marginBottom={sizes.s + 2} padding={0} overflow="hidden">
              <Button flex={0} shadow={false} align="flex-start" padding={sizes.sm} onPress={() => choose(customerOf(item))}>
                <Text p semibold>
                  {item.name}
                </Text>
                {[item.document ? formatDocument(item.document) : null, item.mobile || item.phone ? formatPhone(item.mobile ?? item.phone) : null]
                  .filter(Boolean)
                  .join(' · ') ? (
                  <Text size={12} color={colors.muted} marginTop={2}>
                    {[item.document ? formatDocument(item.document) : null, item.mobile || item.phone ? formatPhone(item.mobile ?? item.phone) : null]
                      .filter(Boolean)
                      .join(' · ')}
                  </Text>
                ) : null}
              </Button>
            </Block>
          )}
          ListHeaderComponent={search.isError ? <Notice message={errorMessage(search.error)} /> : undefined}
          ListEmptyComponent={
            search.isPending ? (
              <ActivityIndicator color={String(colors.primary)} />
            ) : (
              <Text center gray>
                {t('customer.none')}
              </Text>
            )
          }
        />
      ) : null}
    </Block>
  );
}
