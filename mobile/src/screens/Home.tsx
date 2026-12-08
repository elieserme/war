/**
 * Início: brand welcome banner and color-coded quick shortcuts to the user's permitted ERP journeys
 * (stock, sales/cart with live item count badge, and service orders).
 */
import React from 'react';
import {StyleSheet, View, type ImageSourcePropType} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Text} from '../components';
import {useAuth} from '../hooks/useAuth';
import {useCart} from '../hooks/useCart';
import {useStore} from '../hooks/useStore';
import {useData, useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import type {ThemeGradients} from '../constants/types';

interface Shortcut {
  key: string;
  permission: string;
  icon: ImageSourcePropType;
  tone: keyof Pick<ThemeGradients, 'primary' | 'success' | 'info' | 'warning'>;
  badge?: number;
  /** The screen of the journey; none while it does not exist */
  to?: 'Stock' | 'Cart' | 'ServiceOrderNew' | 'ServiceOrders';
}

export default function Home() {
  const {t} = useTranslation();
  const {isDark} = useData();
  const {user, company, can} = useAuth();
  const {store} = useStore();
  const {assets, colors, gradients, sizes} = useTheme();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {count} = useCart();
  const firstName = user?.name.trim().split(/\s+/)[0] ?? '';
  const contextLabel = [company?.tradeName, store?.name].filter(Boolean).join(' · ');

  const allShortcuts: Shortcut[] = [
    {key: 'stock', permission: 'products.read', icon: assets.search, tone: 'primary', to: 'Stock'},
    {key: count ? 'cart' : 'sale', permission: 'sales.create', icon: assets.basket, tone: 'success', badge: count || undefined, to: 'Cart'},
    {key: 'newServiceOrder', permission: 'service_orders.create', icon: assets.document, tone: 'info', to: 'ServiceOrderNew'},
    {key: 'serviceOrders', permission: 'service_orders.read', icon: assets.settings, tone: 'warning', to: 'ServiceOrders'},
  ];
  const shortcuts = allShortcuts.filter((item) => can(item.permission));

  const width = (sizes.width - sizes.padding * 2 - sizes.sm) / 2;
  const heroGradient = isDark ? ['#7C31F6', '#3B1782'] : ['#864FFE', '#5B21B6'];

  return (
    <Block scroll padding={sizes.padding} showsVerticalScrollIndicator={false} contentContainerStyle={{paddingBottom: sizes.xxl}}>
      <Block
        flex={0}
        gradient={heroGradient}
        start={[0, 0]}
        end={[1, 1]}
        radius={22}
        padding={sizes.m}
        marginBottom={sizes.m}
        overflow="hidden"
        shadow>
        {/* Decorative translucent rings echoing the decisao.net brand mark */}
        <View pointerEvents="none" style={[styles.ringLarge, {borderColor: 'rgba(255,255,255,0.14)'}]} />
        <View pointerEvents="none" style={[styles.ringSmall, {borderColor: 'rgba(255,255,255,0.18)'}]} />

        <Block row flex={0} align="center" marginBottom={sizes.s}>
          <Block
            flex={0}
            width={28}
            height={28}
            radius={9}
            align="center"
            justify="center"
            color="rgba(255,255,255,0.18)"
            marginRight={sizes.s}>
            <Image source={assets.logo} color={colors.white} width={16} height={16} radius={0} />
          </Block>
          <Text size={13} semibold white opacity={0.9}>
            {t('app.name')}
          </Text>
        </Block>

        <Text h4 bold white marginBottom={contextLabel ? sizes.s : 0}>
          {t('home.greeting', {name: firstName})}
        </Text>

        {contextLabel ? (
          <Block
            flex={0}
            align="flex-start"
            radius={999}
            paddingHorizontal={sizes.s + 4}
            paddingVertical={4}
            color="rgba(255,255,255,0.16)"
            style={{alignSelf: 'flex-start'}}>
            <Text size={12} semibold white numberOfLines={1}>
              {contextLabel}
            </Text>
          </Block>
        ) : null}
      </Block>

      <Block row wrap="wrap" justify="space-between">
        {shortcuts.map((item) => (
          <Block key={item.key} card flex={0} width={width} padding={0} marginBottom={sizes.sm} overflow="hidden">
            <Button
              flex={0}
              shadow={false}
              align="flex-start"
              padding={sizes.sm + 2}
              disabled={!item.to}
              onPress={() => item.to && navigation.navigate(item.to)}
              accessibilityRole="button"
              accessibilityLabel={item.to ? t(`home.shortcuts.${item.key}`, {count}) : `${t(`home.shortcuts.${item.key}`)}, ${t('home.soon')}`}>
              <Block row flex={0} width="100%" justify="space-between" align="flex-start" marginBottom={sizes.sm + 2}>
                <Block
                  flex={0}
                  align="center"
                  justify="center"
                  radius={14}
                  width={sizes.xl}
                  height={sizes.xl}
                  gradient={gradients[item.tone]}>
                  <Image source={item.icon} color={colors.white} radius={0} width={20} height={20} />
                </Block>
                {item.badge ? (
                  <Block
                    flex={0}
                    radius={999}
                    paddingHorizontal={sizes.s}
                    paddingVertical={2}
                    color={colors.primarySoft}
                    style={{borderWidth: 1, borderColor: `${String(colors.primary)}40`}}>
                    <Text size={12} bold color={colors.primary}>
                      {item.badge}
                    </Text>
                  </Block>
                ) : null}
              </Block>
              <Text p semibold color={colors.text}>
                {t(`home.shortcuts.${item.key}`, {count})}
              </Text>
              {item.to ? null : (
                <Text size={12} color={colors.muted} marginTop={2}>
                  {t('home.soon')}
                </Text>
              )}
            </Button>
          </Block>
        ))}
      </Block>

      {shortcuts.length === 0 ? (
        <Block card flex={0} padding={sizes.m}>
          <Text color={colors.muted}>{t('home.nothing')}</Text>
        </Block>
      ) : null}
    </Block>
  );
}

const styles = StyleSheet.create({
  ringLarge: {
    position: 'absolute',
    width: 140,
    height: 140,
    borderRadius: 70,
    borderWidth: 18,
    right: -36,
    top: -32,
  },
  ringSmall: {
    position: 'absolute',
    width: 54,
    height: 54,
    borderRadius: 27,
    borderWidth: 8,
    right: 78,
    bottom: -18,
  },
});
