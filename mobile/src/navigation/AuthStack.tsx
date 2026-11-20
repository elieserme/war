/** Signed out (07 §5): SignIn and ForgotPassword. AcceptInvite (the link) opens over any state, in navigation/App.tsx. */
import React from 'react';
import {CardStyleInterpolators, createStackNavigator} from '@react-navigation/stack';

import {ForgotPassword, SignIn} from '../screens';
import type {AuthStackParams} from './types';

const Stack = createStackNavigator<AuthStackParams>();

export default function AuthStack() {
  return (
    <Stack.Navigator
      screenOptions={{headerShown: false, cardStyleInterpolator: CardStyleInterpolators.forHorizontalIOS}}>
      <Stack.Screen name="SignIn" component={SignIn} />
      <Stack.Screen name="ForgotPassword" component={ForgotPassword} />
    </Stack.Navigator>
  );
}
