/**
 * Perfil (07 §4, from the template's Profile.tsx): avatar, name, e-mail, the company and store
 * of now, and the roles. The template's posts, followers and album are gone.
 */
import React from 'react';
import {Platform} from 'react-native';
import {useNavigation} from '@react-navigation/native';
import type {StackNavigationProp} from '@react-navigation/stack';

import {Block, Button, Image, Text} from '../components';
import {useAuth} from '../hooks/useAuth';
import {useStore} from '../hooks/useStore';
import {useTheme, useTranslation} from '../hooks';
import type {AppStackParams} from '../navigation/types';
import {initials, roleLabel} from '../shared/labels';

const isAndroid = Platform.OS === 'android';

export default function Profile() {
  const {t} = useTranslation();
  const {user, company, roles} = useAuth();
  const {store} = useStore();
  const navigation = useNavigation<StackNavigationProp<AppStackParams>>();
  const {assets, colors, gradients, sizes} = useTheme();
  const avatar = user?.avatarThumbUrl ?? user?.avatarUrl;

  const rows: [string, string | undefined][] = [
    [t('profile.email'), user?.email],
    [t('profile.phone'), user?.phone ?? undefined],
    [t('profile.company'), company?.tradeName],
    [t('profile.store'), store?.name],
    [t('profile.roles'), roles.map(roleLabel).join(', ')],
    [t('profile.mfa'), user?.mfaEnabled ? t('profile.mfaOn') : t('profile.mfaOff')],
  ];

  return (
    <Block safe marginTop={sizes.md}>
      <Block
        scroll
        paddingHorizontal={sizes.s}
        showsVerticalScrollIndicator={false}
        contentContainerStyle={{paddingBottom: sizes.padding}}>
        <Image
          background
          resizeMode="cover"
          padding={sizes.sm}
          paddingBottom={sizes.l}
          radius={sizes.cardRadius}
          source={assets.background}>
          <Button row flex={0} justify="flex-start" onPress={() => navigation.goBack()}>
            <Image
              radius={0}
              width={10}
              height={18}
              color={colors.white}
              source={assets.arrow}
              transform={[{rotate: '180deg'}]}
            />
            <Text p white marginLeft={sizes.s}>
              {t('profile.title')}
            </Text>
          </Button>
          <Block flex={0} align="center" marginVertical={sizes.sm}>
            {avatar ? (
              <Image width={64} height={64} marginBottom={sizes.sm} source={{uri: avatar}} />
            ) : (
              <Block
                flex={0}
                width={64}
                height={64}
                radius={sizes.sm}
                align="center"
                justify="center"
                marginBottom={sizes.sm}
                color="rgba(255,255,255,0.2)">
                <Text h5 white>
                  {initials(user?.name)}
                </Text>
              </Block>
            )}
            <Text h5 center white>
              {user?.name}
            </Text>
            <Text p center white>
              {company?.tradeName}
            </Text>
          </Block>
        </Image>

        <Block
          flex={0}
          radius={sizes.sm}
          shadow={!isAndroid}
          marginTop={-sizes.l}
          marginHorizontal="8%"
          color="rgba(255,255,255,0.2)">
          <Block
            blur
            flex={0}
            intensity={100}
            radius={sizes.sm}
            overflow="hidden"
            tint={colors.blurTint}
            padding={sizes.sm}
            renderToHardwareTextureAndroid>
            {rows
              .filter(([, value]) => value)
              .map(([label, value]) => (
                <Block key={label} flex={0} marginBottom={sizes.s}>
                  <Text size={12} gray>
                    {label}
                  </Text>
                  <Text p>{value}</Text>
                </Block>
              ))}
          </Block>
        </Block>

        <Block paddingHorizontal={sizes.sm} marginTop={sizes.sm}>
          <Button gradient={gradients.primary} onPress={() => navigation.navigate('Settings')}>
            <Text white bold transform="uppercase">
              {t('profile.settings')}
            </Text>
          </Button>
        </Block>
      </Block>
    </Block>
  );
}
