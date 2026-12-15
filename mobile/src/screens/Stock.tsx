/**
 * Estoque (07 §8.1, from the template's Home.tsx): the search by name, SKU or barcode, the
 * Produtos/Serviços tabs of the template and the cards with the quantity available in the store
 * (the balances of a page of cards in one call). The scanner button opens Scan. Opened by the cart
 * (pick), a tap puts the product in the sale and goes back to it (07 §9.1). Lotes e séries opens
 * the search of the lots and serial numbers (04 §6.3).
 */
import React, {useCallback, useMemo, useState} from 'react';
import {ActivityIndicator, FlatList, RefreshControl} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';
import {useQueries} from '@tanstack/react-query';

import {Block, Button, Image, Input, Text} from '../components';
import Notice from '../components/erp/Notice';
import ProductCard from '../components/erp/ProductCard';
import {errorMessage} from '../api/client';
import {availabilityQuery, useProducts, type ProductKind} from '../api/stock';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {useDebounced} from '../hooks/useDebounced';
import type {Product} from '../api/types';
import {addProduct} from '../shared/sale';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {useLocalDb} from '../sync/context';

export default function Stock() {
  const {t} = useTranslation();
  const db = useLocalDb();
  const {company, can} = useAuth();
  const {storeId} = useStore();
  const {assets, colors, fonts, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const route = useRoute<RouteProp<AppStackParams, 'Stock'>>();

  const pick = !!route.params?.pick;
  const {update} = useCart();
  const [text, setText] = useState(route.params?.q ?? '');
  const [kind, setKind] = useState<ProductKind>('product');

  // A code the scanner did not find comes back as the search (the "state from props" pattern)
  const [shownQ, setShownQ] = useState(route.params?.q);
  if (shownQ !== route.params?.q) {
    setShownQ(route.params?.q);
    if (route.params?.q !== undefined) setText(route.params.q);
  }

  const q = useDebounced(text.trim());
  const list = useProducts(q, kind, company?.id);
  const pages = useMemo(() => list.data?.pages ?? [], [list.data]);
  const products = useMemo(() => pages.flatMap((page) => page.rows), [pages]);

  // The balances of each page of cards, in the store of now
  const seeStock = can('stock.read') && kind === 'product';
  const balances = useQueries({
    queries: pages.map((page) => availabilityQuery(page.rows.filter((p) => p.controlsStock).map((p) => p.id), storeId, seeStock, db)),
  });
  const pageOf = useMemo(() => new Map(pages.flatMap((page, index) => page.rows.map((p) => [p.id, index] as const))), [pages]);
  // undefined while the balances of its page load (or without stock.read); no row is 0
  const availableOf = (id: string) => {
    const data = seeStock ? balances[pageOf.get(id) ?? -1]?.data : undefined;
    return data ? (data[id] ?? 0) : undefined;
  };

  // One function for every card (ProductCard is memo)
  const onProduct = useCallback(
    (item: Product) => {
      if (!pick) return navigation.navigate('Product', {id: item.id, name: item.name});
      update((cart) => ({...cart, lines: addProduct(cart.lines, item)}));
      navigation.goBack();
    },
    [pick, navigation, update],
  );

  const tab = (value: ProductKind, label: string) => {
    const active = kind === value;
    return (
      <Button
        flex={1}
        shadow={false}
        height={38}
        radius={10}
        gradient={active ? gradients.primary : undefined}
        onPress={() => setKind(value)}
        accessibilityRole="tab"
        accessibilityState={{selected: active}}>
        <Block row flex={0} align="center" justify="center">
          <Image
            source={value === 'product' ? assets.basket : assets.settings}
            color={active ? colors.white : colors.icon}
            radius={0}
            width={14}
            height={14}
            marginRight={sizes.s}
          />
          <Text size={14} font={fonts[active ? 'semibold' : 'normal']} color={active ? colors.white : colors.text}>
            {label}
          </Text>
        </Block>
      </Button>
    );
  };

  return (
    <Block>
      <Block
        flex={0}
        color={colors.card}
        paddingHorizontal={sizes.padding}
        paddingTop={sizes.s + 2}
        paddingBottom={sizes.sm}
        style={{borderBottomWidth: 1, borderBottomColor: colors.border}}>
        <Block row flex={0} align="center">
          <Block>
            <Input
              search
              value={text}
              placeholder={t('stock.search')}
              onChangeText={setText}
              autoCorrect={false}
              autoCapitalize="none"
              returnKeyType="search"
              accessibilityLabel={t('stock.search')}
            />
          </Block>
          <Button
            gradient={gradients.primary}
            marginLeft={sizes.s}
            width={sizes.inputHeight}
            height={sizes.inputHeight}
            onPress={() => (pick ? navigation.replace('Scan', {pick}) : navigation.navigate('Scan'))}
            accessibilityRole="button"
            accessibilityLabel={t('stock.scan')}>
            <Image source={assets.search} color={colors.white} radius={0} />
          </Button>
        </Block>

        <Block
          row
          flex={0}
          align="center"
          marginTop={sizes.s + 4}
          padding={4}
          radius={13}
          color={colors.surface}
          style={{borderWidth: 1, borderColor: colors.border}}>
          {tab('product', t('stock.products'))}
          {tab('service', t('stock.services'))}
          {can('stock.read') && !pick ? (
            <Button
              flex={1}
              shadow={false}
              height={38}
              radius={10}
              onPress={() => navigation.navigate('Lots', text.trim() ? {q: text.trim()} : undefined)}
              accessibilityRole="link">
              <Text size={14} color={colors.text}>
                {t('lots.title')}
              </Text>
            </Button>
          ) : null}
        </Block>
      </Block>

      <FlatList
        data={products}
        keyExtractor={(item) => item.id}
        contentContainerStyle={{padding: sizes.padding, paddingBottom: sizes.xxl}}
        keyboardShouldPersistTaps="handled"
        onEndReachedThreshold={0.4}
        onEndReached={() => list.hasNextPage && !list.isFetchingNextPage && list.fetchNextPage()}
        refreshControl={<RefreshControl refreshing={list.isRefetching && !list.isFetchingNextPage} onRefresh={() => void list.refetch()} />}
        renderItem={({item}) => (
          <ProductCard product={item} available={availableOf(item.id)} onPress={onProduct} />
        )}
        ListHeaderComponent={
          list.isError ? (
            <Block flex={0}>
              <Notice message={errorMessage(list.error)} />
              <Button flex={0} gray marginBottom={sizes.sm} onPress={() => list.refetch()}>
                <Text white semibold>
                  {t('stock.retry')}
                </Text>
              </Button>
            </Block>
          ) : undefined
        }
        ListEmptyComponent={
          list.isPending ? (
            <ActivityIndicator color={String(colors.primary)} />
          ) : list.isError ? undefined : (
            <Text center gray>
              {q ? t('stock.emptySearch', {q}) : t('stock.empty')}
            </Text>
          )
        }
        ListFooterComponent={list.isFetchingNextPage ? <ActivityIndicator color={String(colors.primary)} /> : undefined}
      />
    </Block>
  );
}
