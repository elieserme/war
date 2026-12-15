/**
 * Lotes e séries (04 §6.3, stock.read): the lots and serial numbers by their code or by the name,
 * SKU or barcode of the product, the first to expire first, each with where it is now (the store
 * of now first). A tap opens its path (Lot); the scanner reads a serial number. With connection
 * only: the lots are not in the sync.
 */
import React, {useMemo, useState} from 'react';
import {ActivityIndicator, FlatList, RefreshControl} from 'react-native';
import {useNavigation, useRoute, type RouteProp} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Input, Switch, Text} from '../components';
import ExpirationChip from '../components/erp/ExpirationChip';
import Notice from '../components/erp/Notice';
import {errorMessage} from '../api/client';
import {useLots} from '../api/lots';
import {useDebounced} from '../hooks/useDebounced';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {formatQuantity} from '../shared/format';
import {placesOf, type StockLot} from '../shared/lots';

export default function Lots() {
  const {t} = useTranslation();
  const {storeId} = useStore();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const route = useRoute<RouteProp<AppStackParams, 'Lots'>>();
  const [text, setText] = useState(route.params?.q ?? '');
  const [inStock, setInStock] = useState(true);
  const q = useDebounced(text.trim());
  const list = useLots(q, inStock);
  const lots = useMemo(() => list.data?.pages.flatMap((page) => page.rows) ?? [], [list.data]);

  const renderLot = ({item}: {item: StockLot}) => {
    const places = placesOf(item, storeId);
    return (
      <Button
        flex={0}
        shadow={false}
        color={colors.card}
        radius={sizes.cardRadius}
        padding={sizes.sm}
        style={{borderWidth: 1, borderColor: String(colors.border)}}
        align="stretch"
        justify="flex-start"
        marginBottom={sizes.sm}
        onPress={() => navigation.navigate('Lot', {id: item.id, code: item.code})}>
        <Block row flex={0} justify="space-between" align="center">
          <Text p semibold numberOfLines={1} style={{flex: 1}}>
            {item.code}
          </Text>
          <Text size={12} gray marginLeft={sizes.s}>
            {item.kind === 'serial' ? t('lots.serial') : t('lots.lot')}
          </Text>
        </Block>
        <Text size={13} numberOfLines={1}>
          {item.name} · {item.sku}
        </Text>
        <Block row flex={0} align="center" marginTop={4}>
          <ExpirationChip date={item.expirationDate} />
        </Block>
        <Text size={12} color={colors.muted} marginTop={4}>
          {places.length
            ? places.map((place) => `${place.storeName} · ${place.warehouseCode}${item.kind === 'serial' ? '' : ` (${formatQuantity(place.quantity)})`}`).join(' · ')
            : t('lots.outOfStock')}
          {item.location ? ` · ${t('product.location')}: ${item.location}` : ''}
        </Text>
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
              placeholder={t('lots.search')}
              onChangeText={setText}
              autoCorrect={false}
              autoCapitalize="none"
              returnKeyType="search"
              accessibilityLabel={t('lots.search')}
            />
          </Block>
          <Button
            gradient={gradients.primary}
            marginLeft={sizes.s}
            width={sizes.inputHeight}
            height={sizes.inputHeight}
            onPress={() => navigation.navigate('Scan')}
            accessibilityRole="button"
            accessibilityLabel={t('stock.scan')}>
            <Image source={assets.search} color={colors.white} radius={0} />
          </Button>
        </Block>
        <Block row flex={0} align="center" justify="space-between" marginTop={sizes.s}>
          <Text>{t('lots.onlyInStock')}</Text>
          <Switch checked={inStock} onPress={setInStock} />
        </Block>
      </Block>

      <FlatList
        data={lots}
        keyExtractor={(item) => item.id}
        renderItem={renderLot}
        contentContainerStyle={{padding: sizes.padding, paddingBottom: sizes.xxl}}
        keyboardShouldPersistTaps="handled"
        onEndReachedThreshold={0.4}
        onEndReached={() => list.hasNextPage && !list.isFetchingNextPage && list.fetchNextPage()}
        refreshControl={<RefreshControl refreshing={list.isRefetching && !list.isFetchingNextPage} onRefresh={() => void list.refetch()} />}
        ListHeaderComponent={list.isError ? <Notice message={errorMessage(list.error)} /> : undefined}
        ListEmptyComponent={
          list.isPending ? (
            <ActivityIndicator color={String(colors.primary)} />
          ) : list.isError ? undefined : (
            <Text center gray>
              {q ? t('lots.emptySearch', {q}) : t('lots.empty')}
            </Text>
          )
        }
        ListFooterComponent={list.isFetchingNextPage ? <ActivityIndicator color={String(colors.primary)} /> : undefined}
      />
    </Block>
  );
}
