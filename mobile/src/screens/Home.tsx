/**
 * Início (07 §4): the big shortcuts to the journeys the user may use: estoque (07 §8), venda (07 §9;
 * a cart in progress shows its count) and the service orders (07 §10).
 */
import React from 'react';
import type {ImageSourcePropType} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Text} from '../components';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';

interface Shortcut {
  key: string;
  permission: string;
  icon: ImageSourcePropType;
  /** The screen of the journey; none while it does not exist */
  to?: 'Stock' | 'Cart' | 'ServiceOrderNew' | 'ServiceOrders';
}

export default function Home() {
  const {t} = useTranslation();
  const {user, company, can} = useAuth();
  const {store} = useStore();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {count} = useCart();
  const firstName = user?.name.trim().split(/\s+/)[0] ?? '';

  const shortcuts: Shortcut[] = [
    {key: 'stock', permission: 'products.read', icon: assets.search, to: 'Stock' as const},
    {key: count ? 'cart' : 'sale', permission: 'sales.create', icon: assets.basket, to: 'Cart' as const},
    {key: 'newServiceOrder', permission: 'service_orders.create', icon: assets.document, to: 'ServiceOrderNew' as const},
    {key: 'serviceOrders', permission: 'service_orders.read', icon: assets.settings, to: 'ServiceOrders' as const},
  ].filter((item) => can(item.permission));

  const width = (sizes.width - sizes.padding * 2 - sizes.sm) / 2;

  return (
    <Block scroll padding={sizes.padding} showsVerticalScrollIndicator={false} contentContainerStyle={{paddingBottom: sizes.xxl}}>
      <Text h5 semibold>
        {t('home.greeting', {name: firstName})}
      </Text>
      <Text marginBottom={sizes.m}>{[company?.tradeName, store?.name].filter(Boolean).join(' · ')}</Text>

      <Block row wrap="wrap" justify="space-between">
        {shortcuts.map((item) => (
          <Block key={item.key} card flex={0} width={width} padding={0} marginBottom={sizes.sm}>
          <Button
            flex={0}
            align="flex-start"
            padding={sizes.sm}
            disabled={!item.to}
            onPress={() => item.to && navigation.navigate(item.to)}
            accessibilityRole="button"
            accessibilityLabel={item.to ? t(`home.shortcuts.${item.key}`, {count}) : `${t(`home.shortcuts.${item.key}`)}, ${t('home.soon')}`}>
            <Block
              flex={0}
              align="center"
              justify="center"
              radius={sizes.s}
              width={sizes.xl}
              height={sizes.xl}
              marginBottom={sizes.sm}
              gradient={gradients.primary}>
              <Image source={item.icon} color={colors.white} radius={0} />
            </Block>
            <Text p semibold>
              {t(`home.shortcuts.${item.key}`, {count})}
            </Text>
            {item.to ? null : (
              <Text size={12} gray>
                {t('home.soon')}
              </Text>
            )}
          </Button>
          </Block>
        ))}
      </Block>

      {shortcuts.length === 0 ? (
        <Block card padding={sizes.sm}>
          <Text>{t('home.nothing')}</Text>
        </Block>
      ) : null}
    </Block>
  );
}
