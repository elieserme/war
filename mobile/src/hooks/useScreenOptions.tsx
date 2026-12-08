/**
 * Stack headers: `stack` opens the drawer, `back` goes back, `profile` shows the avatar.
 */
import React from 'react';
import {StyleSheet, TouchableOpacity} from 'react-native';
import {DrawerActions, type ParamListBase} from '@react-navigation/native';
import {CardStyleInterpolators, type StackNavigationOptions, type StackNavigationProp} from '@react-navigation/stack';

import Block from '../components/Block';
import Button from '../components/Button';
import Image from '../components/Image';
import Text from '../components/Text';
import useTheme from './useTheme';
import {useAuth} from './useAuth';
import {initials} from '../shared/labels';

export default function useScreenOptions() {
  const {user} = useAuth();
  const {icons, colors, gradients, sizes} = useTheme();
  const avatar = user?.avatarThumbUrl ?? user?.avatarUrl;

  type Options = (props: {navigation: StackNavigationProp<ParamListBase>}) => StackNavigationOptions;

  const stack: Options = ({navigation}) => ({
    headerStyle: {
      elevation: 0,
      shadowOpacity: 0,
      backgroundColor: String(colors.card),
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderBottomColor: String(colors.border),
    },
    headerTitleAlign: 'left',
    headerTitleContainerStyle: {marginLeft: -sizes.s},
    headerLeftContainerStyle: {paddingLeft: sizes.s},
    headerRightContainerStyle: {paddingRight: sizes.s},
    cardStyleInterpolator: CardStyleInterpolators.forHorizontalIOS,
    headerTitle: ({children}) => (
      <Text size={17} semibold color={colors.text}>
        {children}
      </Text>
    ),
    headerLeft: () => (
      <Button shadow={false} onPress={() => navigation.dispatch(DrawerActions.toggleDrawer())} accessibilityLabel="Menu">
        <Image source={icons.menu} radius={0} color={colors.icon} />
      </Button>
    ),
    headerRight: () => null,
  });

  const back: Options = (props) => ({
    ...stack(props),
    headerLeft: () => (
      <Button shadow={false} onPress={() => props.navigation.goBack()} accessibilityLabel="Voltar">
        <Image
          radius={0}
          width={10}
          height={18}
          color={colors.icon}
          source={icons.arrow}
          transform={[{rotate: '180deg'}]}
        />
      </Button>
    ),
  });

  const profile: Options = (props) => ({
    ...stack(props),
    headerRight: () => (
      <Block row flex={0} align="center" marginRight={sizes.sm}>
        <TouchableOpacity onPress={() => props.navigation.navigate('Profile')} accessibilityLabel="Perfil" activeOpacity={0.75}>
          {avatar ? (
            <Image
              radius={16}
              width={32}
              height={32}
              source={{uri: avatar}}
              style={{borderWidth: 1.5, borderColor: colors.primary}}
            />
          ) : (
            <Block flex={0} width={32} height={32} radius={16} align="center" justify="center" gradient={gradients.primary}>
              <Text white bold size={12}>
                {initials(user?.name)}
              </Text>
            </Block>
          )}
        </TouchableOpacity>
      </Block>
    ),
  });

  return {stack, back, profile};
}
