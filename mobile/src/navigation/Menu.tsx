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
    outputRange: [0, 16],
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
          borderColor: colors.card,
          borderWidth: isDrawerOpen ? 1 : 0,
        },
      ])}>
      <Screens />
    </Animated.View>
  );
};

/*
 * The drawer of the template with the items of the ERP (07 §6); each journey joins it with its
 * phase, hidden without its permission (stock.read, sales.create, service_orders.read,
 * cash_sessions.open).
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
    ...(can('sales.create') ? [{name: t('navigation.cart'), to: 'Cart' as const, icon: assets.basket}] : []),
    ...(can('service_orders.read') ? [{name: t('navigation.serviceOrders'), to: 'ServiceOrders' as const, icon: assets.document}] : []),
    {name: t('navigation.profile'), to: 'Profile', icon: assets.profile},
    {name: t('navigation.settings'), to: 'Settings', icon: assets.settings},
  ];

  return (
    <DrawerContentScrollView
      {...props}
      scrollEnabled
      renderToHardwareTextureAndroid
      contentContainerStyle={{paddingBottom: sizes.padding}}>
      <Block paddingHorizontal={sizes.padding}>
        <Block flex={0} row align="center" marginBottom={sizes.l}>
          <Image radius={0} width={33} height={33} color={colors.text} source={assets.logo} marginRight={sizes.sm} />
          {/* Two tight lines (16, not the 22 of the text), as tall as the logo and centered on it */}
          <Block>
            <Text size={12} lineHeight={16} semibold>
              {t('app.name')}
            </Text>
            <Text size={12} lineHeight={16} numberOfLines={1}>
              {company?.tradeName}
            </Text>
          </Block>
        </Block>

        {screens.map((screen) => {
          const isActive = active === screen.to;
          return (
            <Button
              row
              justify="flex-start"
              marginBottom={sizes.s}
              key={screen.to}
              onPress={() => handleNavigation(screen.to)}
              accessibilityRole="button"
              accessibilityState={{selected: isActive}}>
              <Block
                flex={0}
                radius={6}
                align="center"
                justify="center"
                width={sizes.md}
                height={sizes.md}
                marginRight={sizes.s}
                gradient={gradients[isActive ? 'primary' : 'white']}>
                <Image radius={0} width={14} height={14} source={screen.icon} color={colors[isActive ? 'white' : 'black']} />
              </Block>
              <Text p semibold={isActive} color={labelColor}>
                {screen.name}
              </Text>
            </Button>
          );
        })}

        <Block flex={0} height={1} marginRight={sizes.md} marginVertical={sizes.sm} gradient={gradients.menu} />

        {db ? (
          <Button row justify="flex-start" marginBottom={sizes.s} onPress={() => handleNavigation('SyncQueue')} accessibilityRole="button">
            <Block>
              <Text color={labelColor} semibold={active === 'SyncQueue'}>
                {t('menu.syncQueue')}
              </Text>
              <SyncLine state={sync} />
            </Block>
          </Button>
        ) : null}

        {store ? (
          <Button
            row
            justify="flex-start"
            marginBottom={sizes.s}
            disabled={stores.length < 2}
            onPress={() => handleNavigation('SelectStore')}>
            <Text color={labelColor} numberOfLines={1}>
              {t('menu.store', {name: store.name})}
            </Text>
          </Button>
        ) : null}

        <Block row flex={0} justify="space-between" marginTop={sizes.s} marginBottom={sizes.sm}>
          <Text color={labelColor}>{t('menu.darkMode')}</Text>
          <Switch checked={isDark} onPress={(checked) => handleIsDark(checked)} />
        </Block>

        <Button row justify="flex-start" onPress={() => void signOut()}>
          <Text p semibold color={labelColor}>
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
            width: '60%',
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
