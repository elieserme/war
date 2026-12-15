import React, {useCallback, useEffect, useState} from 'react';
import {Animated, ImageSourcePropType, StyleSheet} from 'react-native';

import {
  useDrawerStatus,
  createDrawerNavigator,
  DrawerContentComponentProps,
  DrawerContentScrollView,
} from '@react-navigation/drawer';

import Screens from './Screens';
import {Block, Text, Switch, Button, Image} from '../components';
import {useData, useTheme, useTranslation} from '../hooks';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import type {AppStackParams} from './types';
import {useSignOut, useSync} from '../hooks/useSync';
import SyncLine from '../components/erp/SyncLine';

const Drawer = createDrawerNavigator();

/* drawer menu screens navigation */
const ScreensStack = () => {
  const {colors} = useTheme();
  const isDrawerOpen = useDrawerStatus() === 'open';
  const [animation] = useState(() => new Animated.Value(0));

  const scale = animation.interpolate({
    inputRange: [0, 1],
    outputRange: [1, 0.88],
  });

  const borderRadius = animation.interpolate({
    inputRange: [0, 1],
    outputRange: [0, 20],
  });

  const animatedStyle = {
    borderRadius: borderRadius,
    transform: [{scale: scale}],
  };

  useEffect(() => {
    Animated.timing(animation, {
      duration: 200,
      useNativeDriver: true,
      toValue: isDrawerOpen ? 1 : 0,
    }).start();
  }, [isDrawerOpen, animation]);

  return (
    <Animated.View
      style={StyleSheet.flatten([
        animatedStyle,
        {
          flex: 1,
          overflow: 'hidden',
          borderColor: colors.border,
          borderWidth: isDrawerOpen ? 1 : 0,
        },
      ])}>
      <Screens />
    </Animated.View>
  );
};

/*
 * The drawer of the app with the ERP journeys; items without permission are hidden.
 */
const DrawerContent = (props: DrawerContentComponentProps) => {
  const {navigation, state} = props;
  const {isDark, handleIsDark} = useData();
  const {t} = useTranslation();
  const {company, can} = useAuth();
  const signOut = useSignOut();
  const {db, state: sync} = useSync();
  const {stores, store} = useStore();
  const {assets, colors, gradients, sizes} = useTheme();
  const labelColor = isDark ? colors.white : colors.text;

  // The screen on top of the stack inside the drawer
  const stack = state.routes[state.index]?.state;
  const active = stack?.routes?.[stack.index ?? 0]?.name ?? 'Home';

  const handleNavigation = useCallback(
    (to: keyof AppStackParams) => {
      navigation.navigate('Screens', {screen: to});
      // Every item is in the same drawer route, already focused: navigating does not close it
      navigation.closeDrawer();
    },
    [navigation],
  );

  const screens: {name: string; to: keyof AppStackParams; icon: ImageSourcePropType}[] = [
    {name: t('navigation.home'), to: 'Home', icon: assets.home},
    ...(can('products.read') ? [{name: t('navigation.stock'), to: 'Stock' as const, icon: assets.search}] : []),
    ...(can('stock.read') ? [{name: t('navigation.lots'), to: 'Lots' as const, icon: assets.document}] : []),
    ...(can('sales.create') ? [{name: t('navigation.cart'), to: 'Cart' as const, icon: assets.basket}] : []),
    ...(can('service_orders.read') ? [{name: t('navigation.serviceOrders'), to: 'ServiceOrders' as const, icon: assets.document}] : []),
    ...(can('cash_sessions.open') ? [{name: t('navigation.cash'), to: 'CashSession' as const, icon: assets.payment}] : []),
    {name: t('navigation.profile'), to: 'Profile', icon: assets.profile},
    {name: t('navigation.settings'), to: 'Settings', icon: assets.settings},
  ];

  return (
    <DrawerContentScrollView
      {...props}
      scrollEnabled
      renderToHardwareTextureAndroid
      contentContainerStyle={{paddingBottom: sizes.padding}}>
      <Block paddingHorizontal={sizes.sm}>
        <Block flex={0} row align="center" marginBottom={sizes.m} paddingHorizontal={sizes.s} paddingTop={sizes.s}>
          <Block
            flex={0}
            width={40}
            height={40}
            radius={12}
            align="center"
            justify="center"
            gradient={gradients.primary}
            marginRight={sizes.s + 4}>
            <Image radius={0} width={22} height={22} color={colors.white} source={assets.logo} />
          </Block>
          <Block>
            <Text size={15} lineHeight={20} bold color={labelColor}>
              {t('app.name')}
            </Text>
            <Text size={12} lineHeight={16} color={colors.muted} numberOfLines={1}>
              {company?.tradeName}
            </Text>
          </Block>
        </Block>

        {screens.map((screen) => {
          const isActive = active === screen.to;
          return (
            <Button
              row
              shadow={false}
              justify="flex-start"
              radius={12}
              paddingHorizontal={sizes.s}
              marginBottom={sizes.xs}
              color={isActive ? colors.primarySoft : 'transparent'}
              key={screen.to}
              onPress={() => handleNavigation(screen.to)}
              accessibilityRole="button"
              accessibilityState={{selected: isActive}}>
              {isActive ? (
                <Block
                  flex={0}
                  radius={10}
                  align="center"
                  justify="center"
                  width={34}
                  height={34}
                  marginRight={sizes.s + 2}
                  gradient={gradients.primary}>
                  <Image radius={0} width={15} height={15} source={screen.icon} color={colors.white} />
                </Block>
              ) : (
                <Block
                  flex={0}
                  radius={10}
                  align="center"
                  justify="center"
                  width={34}
                  height={34}
                  marginRight={sizes.s + 2}
                  color={isDark ? colors.surface : colors.card}
                  style={{borderWidth: 1, borderColor: colors.border}}>
                  <Image radius={0} width={15} height={15} source={screen.icon} color={colors.icon} />
                </Block>
              )}
              <Text p semibold={isActive} color={isActive ? colors.primary : labelColor}>
                {screen.name}
              </Text>
            </Button>
          );
        })}

        <Block flex={0} height={1} marginHorizontal={sizes.s} marginVertical={sizes.sm} gradient={gradients.menu} />

        {db ? (
          <Button
            row
            shadow={false}
            justify="flex-start"
            paddingHorizontal={sizes.s}
            marginBottom={sizes.xs}
            onPress={() => handleNavigation('SyncQueue')}
            accessibilityRole="button">
            <Block>
              <Text color={active === 'SyncQueue' ? colors.primary : labelColor} semibold={active === 'SyncQueue'}>
                {t('menu.syncQueue')}
              </Text>
              <SyncLine state={sync} />
            </Block>
          </Button>
        ) : null}

        {store ? (
          <Button
            row
            shadow={false}
            justify="flex-start"
            paddingHorizontal={sizes.s}
            marginBottom={sizes.xs}
            disabled={stores.length < 2}
            onPress={() => handleNavigation('SelectStore')}>
            <Text color={labelColor} numberOfLines={1}>
              {t('menu.store', {name: store.name})}
            </Text>
          </Button>
        ) : null}

        <Block row flex={0} align="center" justify="space-between" paddingHorizontal={sizes.s} marginTop={sizes.s} marginBottom={sizes.sm}>
          <Text color={labelColor}>{t('menu.darkMode')}</Text>
          <Switch checked={isDark} onPress={(checked) => handleIsDark(checked)} />
        </Block>

        <Button row shadow={false} justify="flex-start" paddingHorizontal={sizes.s} onPress={() => void signOut()}>
          <Text p semibold color={colors.danger}>
            {t('menu.signOut')}
          </Text>
        </Button>
      </Block>
    </DrawerContentScrollView>
  );
};

/* drawer menu navigation */
export default function Menu() {
  const {isDark} = useData();
  const {gradients} = useTheme();

  return (
    <Block gradient={gradients[isDark ? 'dark' : 'light']}>
      <Drawer.Navigator
        screenOptions={{
          drawerType: 'slide',
          overlayColor: 'transparent',
          drawerStyle: {
            flex: 1,
            width: '66%',
            borderRightWidth: 0,
            backgroundColor: 'transparent',
          },
          headerShown: false,
        }}
        drawerContent={(props) => <DrawerContent {...props} />}>
        <Drawer.Screen name="Screens" component={ScreensStack} />
      </Drawer.Navigator>
    </Block>
  );
}
