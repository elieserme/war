/** The stack of the template, with the screens of the ERP (07 §4). */
import React from 'react';
import {createStackNavigator} from '@react-navigation/stack';

import {
  About,
  SyncQueue,
  Cart,
  CashSession,
  ChangePassword,
  Certificate,
  Sessions,
  CustomerPicker,
  Home,
  Lot,
  Lots,
  OpenCash,
  Payment,
  Product,
  Profile,
  SaleDone,
  Scan,
  SelectCompany,
  SelectStore,
  ServiceOrder,
  ServiceOrderComplete,
  ServiceOrderDeliver,
  ServiceOrderItems,
  ServiceOrderNew,
  ServiceOrders,
  Settings,
  Stock,
} from '../screens';
import {useScreenOptions, useTranslation} from '../hooks';
import type {AppStackParams} from './types';

const Stack = createStackNavigator<AppStackParams>();

export default function Screens() {
  const {t} = useTranslation();
  const options = useScreenOptions();

  return (
    <Stack.Navigator screenOptions={options.stack}>
      <Stack.Screen name="Home" component={Home} options={(props) => ({...options.profile(props), title: t('navigation.home')})} />
      <Stack.Screen name="Profile" component={Profile} options={{headerShown: false}} />
      <Stack.Screen name="Settings" component={Settings} options={(props) => ({...options.profile(props), title: t('navigation.settings')})} />
      <Stack.Screen name="SelectCompany" component={SelectCompany} options={(props) => ({...options.back(props), title: t('navigation.company')})} />
      <Stack.Screen name="SelectStore" component={SelectStore} options={(props) => ({...options.back(props), title: t('navigation.store')})} />
      <Stack.Screen name="Stock" component={Stock} options={(props) => ({...options.back(props), title: t('navigation.stock')})} />
      <Stack.Screen name="Scan" component={Scan} options={{headerShown: false, presentation: 'modal'}} />
      <Stack.Screen
        name="Product"
        component={Product}
        options={(props) => ({...options.back(props), title: props.route.params.name ?? t('navigation.product')})}
      />
      <Stack.Screen name="Lots" component={Lots} options={(props) => ({...options.back(props), title: t('navigation.lots')})} />
      <Stack.Screen name="Lot" component={Lot} options={(props) => ({...options.back(props), title: props.route.params.code ?? t('navigation.lot')})} />
      <Stack.Screen name="Cart" component={Cart} options={(props) => ({...options.back(props), title: t('navigation.cart')})} />
      <Stack.Screen name="CustomerPicker" component={CustomerPicker} options={(props) => ({...options.back(props), title: t('navigation.customer')})} />
      <Stack.Screen name="Payment" component={Payment} options={(props) => ({...options.back(props), title: t('navigation.payment')})} />
      <Stack.Screen name="CashSession" component={CashSession} options={(props) => ({...options.back(props), title: t('navigation.cash')})} />
      <Stack.Screen name="OpenCash" component={OpenCash} options={(props) => ({...options.back(props), title: t('navigation.openCash')})} />
      <Stack.Screen name="SaleDone" component={SaleDone} options={{headerShown: false, gestureEnabled: false}} />
      <Stack.Screen name="ServiceOrders" component={ServiceOrders} options={(props) => ({...options.back(props), title: t('navigation.serviceOrders')})} />
      <Stack.Screen name="ServiceOrderNew" component={ServiceOrderNew} options={(props) => ({...options.back(props), title: t('navigation.newServiceOrder')})} />
      <Stack.Screen
        name="ServiceOrder"
        component={ServiceOrder}
        options={(props) => ({...options.back(props), title: props.route.params.code ?? t('navigation.serviceOrder')})}
      />
      <Stack.Screen name="ServiceOrderItems" component={ServiceOrderItems} options={(props) => ({...options.back(props), title: t('navigation.serviceOrderItems')})} />
      <Stack.Screen
        name="ServiceOrderComplete"
        component={ServiceOrderComplete}
        options={(props) => ({...options.back(props), title: t('navigation.serviceOrderComplete')})}
      />
      <Stack.Screen name="ServiceOrderDeliver" component={ServiceOrderDeliver} options={(props) => ({...options.back(props), title: t('navigation.serviceOrderDeliver')})} />
      <Stack.Screen name="ChangePassword" component={ChangePassword} options={(props) => ({...options.back(props), title: t('navigation.password')})} />
      <Stack.Screen name="Certificate" component={Certificate} options={(props) => ({...options.back(props), title: t('navigation.certificate')})} />
      <Stack.Screen name="Sessions" component={Sessions} options={(props) => ({...options.back(props), title: t('navigation.sessions')})} />
      <Stack.Screen name="About" component={About} options={(props) => ({...options.back(props), title: t('navigation.about')})} />
      <Stack.Screen name="SyncQueue" component={SyncQueue} options={(props) => ({...options.back(props), title: t('navigation.syncQueue')})} />
    </Stack.Navigator>
  );
}
