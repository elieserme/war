/**
 * Entrar com o Google e com a Apple (02 §5.7), under the e-mail and password of SignIn: each
 * button shows only when the build and the device offer it (auth/social.ts). Apple's is the native
 * button, as Apple requires.
 */
import React, {useEffect, useState} from 'react';
import {useColorScheme} from 'react-native';
import Ionicons from '@expo/vector-icons/Ionicons';

import {apple as appleModule, appleAvailable, appleToken, googleAvailable, googleToken, type SocialToken} from '../../auth/social';
import {Block, Button, Text} from '..';
import {useTheme, useTranslation} from '../../hooks';

export default function SocialButtons({
  disabled,
  onToken,
  onError,
}: {
  disabled: boolean;
  /** The ID token of the provider: the screen signs in with it */
  onToken: (token: SocialToken) => void;
  onError: (error: unknown) => void;
}) {
  const {t} = useTranslation();
  const {colors, sizes} = useTheme();
  const scheme = useColorScheme();
  const [apple, setApple] = useState(false);

  useEffect(() => {
    let alive = true;
    appleAvailable().then((available) => alive && setApple(available));
    return () => {
      alive = false;
    };
  }, []);

  if (!googleAvailable && !apple) return null;

  async function take(get: () => Promise<SocialToken | null>) {
    try {
      const token = await get();
      if (token) onToken(token);
    } catch (error) {
      onError(error);
    }
  }

  const AppleButton = apple ? appleModule() : null;

  return (
    <>
      <Block row flex={0} align="center" marginVertical={sizes.s}>
        <Block flex={1} height={1} color={colors.gray} style={{opacity: 0.3}} />
        <Text size={13} gray marginHorizontal={sizes.s}>{t('auth.social.or')}</Text>
        <Block flex={1} height={1} color={colors.gray} style={{opacity: 0.3}} />
      </Block>
      {googleAvailable && (
        <Button
          id="signin-google"
          outlined
          gray
          shadow={false}
          marginBottom={sizes.s}
          disabled={disabled}
          onPress={() => take(googleToken)}>
          <Block row flex={0} align="center">
            <Ionicons name="logo-google" size={18} color={colors.text as string} />
            <Text semibold marginLeft={sizes.s}>{t('auth.social.google')}</Text>
          </Block>
        </Button>
      )}
      {AppleButton && (
        <AppleButton.AppleAuthenticationButton
          buttonType={AppleButton.AppleAuthenticationButtonType.SIGN_IN}
          buttonStyle={scheme === 'dark' ? AppleButton.AppleAuthenticationButtonStyle.WHITE : AppleButton.AppleAuthenticationButtonStyle.BLACK}
          cornerRadius={sizes.buttonRadius}
          style={{height: sizes.xl, marginBottom: sizes.s, opacity: disabled ? 0.5 : 1}}
          onPress={() => !disabled && take(appleToken)}
        />
      )}
    </>
  );
}
