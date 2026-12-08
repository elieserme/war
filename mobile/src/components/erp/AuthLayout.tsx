/**
 * The frame of the auth screens: a crisp brand gradient header with the title,
 * and an elevated bordered card overlapping it with the form.
 */
import React from 'react';
import {Platform, StyleSheet, View} from 'react-native';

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
          <Block
            flex={0}
            gradient={['#864FFE', '#5B21B6', '#181D26']}
            start={[0, 0]}
            end={[1, 1]}
            padding={sizes.m}
            radius={22}
            overflow="hidden"
            height={196}>
            <View pointerEvents="none" style={[styles.ringLarge, {borderColor: 'rgba(255,255,255,0.12)'}]} />
            <View pointerEvents="none" style={[styles.ringSmall, {borderColor: 'rgba(255,255,255,0.16)'}]} />

            {onBack ? (
              <Button row flex={0} shadow={false} justify="flex-start" onPress={onBack}>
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
                <Block
                  flex={0}
                  width={34}
                  height={34}
                  radius={10}
                  align="center"
                  justify="center"
                  color="rgba(255,255,255,0.18)">
                  <Image radius={0} width={20} height={20} color={colors.white} source={assets.logo} />
                </Block>
                <Text p white bold marginLeft={sizes.s + 2}>
                  {t('app.name')}
                </Text>
              </Block>
            )}
            <Text h4 bold center white marginTop={sizes.m}>
              {title}
            </Text>
          </Block>
        </Block>
        <Block keyboard marginTop={-44} behavior={!isAndroid ? 'padding' : 'height'}>
          <Block
            flex={0}
            radius={20}
            marginHorizontal="4%"
            shadow
            color={colors.card}
            style={{borderWidth: 1, borderColor: colors.border}}>
            <Block
              flex={0}
              radius={20}
              overflow="hidden"
              justify="space-evenly"
              paddingVertical={sizes.m}>
              {subtitle ? (
                <Text size={14} center color={colors.muted} marginBottom={sizes.m} paddingHorizontal={sizes.m}>
                  {subtitle}
                </Text>
              ) : null}
              <Block flex={0} paddingHorizontal={sizes.m}>
                {children}
              </Block>
            </Block>
          </Block>
        </Block>
      </Block>
    </Block>
  );
}

const styles = StyleSheet.create({
  ringLarge: {
    position: 'absolute',
    width: 170,
    height: 170,
    borderRadius: 85,
    borderWidth: 22,
    right: -40,
    top: -36,
  },
  ringSmall: {
    position: 'absolute',
    width: 72,
    height: 72,
    borderRadius: 36,
    borderWidth: 10,
    left: -18,
    bottom: 12,
  },
});
