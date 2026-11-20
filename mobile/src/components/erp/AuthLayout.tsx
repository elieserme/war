/**
 * The frame of the auth screens (07 §4, from the template's Login.tsx): the header image with
 * the title, and the blurred card over it with the form.
 */
import React from 'react';
import {Platform} from 'react-native';

import {Block, Button, Image, Text} from '..';
import {useTheme, useTranslation} from '../../hooks';

const isAndroid = Platform.OS === 'android';

export default function AuthLayout({
  title,
  subtitle,
  onBack,
  children,
}: {
  title: string;
  subtitle?: string;
  /** A "Voltar" over the header (ForgotPassword); none on SignIn. */
  onBack?: () => void;
  children: React.ReactNode;
}) {
  const {t} = useTranslation();
  const {assets, colors, sizes} = useTheme();

  return (
    <Block safe marginTop={sizes.md}>
      <Block paddingHorizontal={sizes.s}>
        <Block flex={0} style={{zIndex: 0}}>
          <Image
            background
            resizeMode="cover"
            padding={sizes.sm}
            radius={sizes.cardRadius}
            source={assets.background}
            height={sizes.height * 0.3}>
            {onBack ? (
              <Button row flex={0} justify="flex-start" onPress={onBack}>
                <Image
                  radius={0}
                  width={10}
                  height={18}
                  color={colors.white}
                  source={assets.arrow}
                  transform={[{rotate: '180deg'}]}
                />
                <Text p white marginLeft={sizes.s}>
                  {t('common.back')}
                </Text>
              </Button>
            ) : (
              <Block row flex={0} align="center">
                <Image radius={0} width={28} height={28} color={colors.white} source={assets.logo} />
                <Text p white semibold marginLeft={sizes.s}>
                  {t('app.name')}
                </Text>
              </Block>
            )}
            <Text h4 center white marginTop={sizes.md}>
              {title}
            </Text>
          </Image>
        </Block>
        <Block keyboard marginTop={-(sizes.height * 0.2 - sizes.l)} behavior={!isAndroid ? 'padding' : 'height'}>
          <Block
            flex={0}
            radius={sizes.sm}
            marginHorizontal="8%"
            shadow={!isAndroid} // no shadow on Android: blur overlay + elevation issue
          >
            <Block
              blur
              flex={0}
              intensity={90}
              radius={sizes.sm}
              overflow="hidden"
              justify="space-evenly"
              tint={colors.blurTint}
              paddingVertical={sizes.sm}>
              {subtitle ? (
                <Text p semibold center marginBottom={sizes.m} paddingHorizontal={sizes.sm}>
                  {subtitle}
                </Text>
              ) : null}
              <Block flex={0} paddingHorizontal={sizes.sm}>
                {children}
              </Block>
            </Block>
          </Block>
        </Block>
      </Block>
    </Block>
  );
}
