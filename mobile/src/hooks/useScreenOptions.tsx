/**
 * The headers of the stack (07 §6, from the template): `stack` opens the drawer, `back` goes
 * back, `profile` shows the avatar. The template's bell and basket come back with their phases
 * (the basket counts the items of the sale in progress; the bell is v1.1). Each is a function of
 * the stack's own navigation (the drawer's would not reach the stack's screens).
 */
import React from 'react';
import {TouchableOpacity} from 'react-native';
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
    headerStyle: {elevation: 0},
    headerTitleAlign: 'left',
    headerTitleContainerStyle: {marginLeft: -sizes.s},
    headerLeftContainerStyle: {paddingLeft: sizes.s},
    headerRightContainerStyle: {paddingRight: sizes.s},
    cardStyleInterpolator: CardStyleInterpolators.forHorizontalIOS,
    headerTitle: ({children}) => <Text p>{children}</Text>,
    headerLeft: () => (
      <Button onPress={() => navigation.dispatch(DrawerActions.toggleDrawer())} accessibilityLabel="Menu">
        <Image source={icons.menu} radius={0} color={colors.icon} />
      </Button>
    ),
    headerRight: () => null,
  });

  const back: Options = (props) => ({
    ...stack(props),
    headerLeft: () => (
      <Button onPress={() => props.navigation.goBack()} accessibilityLabel="Voltar">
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
      <Block row flex={0} align="center" marginRight={sizes.padding}>
        <TouchableOpacity onPress={() => props.navigation.navigate('Profile')} accessibilityLabel="Perfil">
          {avatar ? (
            <Image radius={6} width={24} height={24} source={{uri: avatar}} />
          ) : (
            <Block flex={0} width={24} height={24} radius={6} align="center" justify="center" gradient={gradients.primary}>
              <Text white bold size={10}>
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
