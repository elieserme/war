/** A row of a list to pick from (a company, a store), in the card style of the template's Settings. */
import React from 'react';

import {Block, Button, Image, Text} from '..';
import {useTheme, useTranslation} from '../../hooks';

export default function ChoiceItem({
  title,
  subtitle,
  current,
  disabled,
  onPress,
}: {
  title: string;
  subtitle?: string;
  current?: boolean;
  disabled?: boolean;
  onPress: () => void;
}) {
  const {t} = useTranslation();
  const {assets, colors, gradients, sizes} = useTheme();
  return (
    <Block card flex={0} padding={0} marginBottom={sizes.sm}>
    <Button
      row
      align="center"
      justify="space-between"
      padding={sizes.sm}
      disabled={disabled}
      onPress={onPress}
      accessibilityRole="button"
      accessibilityState={{selected: !!current, disabled: !!disabled}}>
      <Block>
        <Text p semibold numberOfLines={1}>
          {title}
        </Text>
        {subtitle ? <Text size={12}>{subtitle}</Text> : null}
      </Block>
      {current ? (
        <Block flex={0} row align="center" radius={sizes.s} paddingHorizontal={sizes.s} gradient={gradients.primary}>
          <Text size={12} white semibold>
            {t('choose.current')}
          </Text>
        </Block>
      ) : (
        <Image source={assets.arrow} color={colors.icon} radius={0} height={18} width={10} />
      )}
    </Button>
    </Block>
  );
}
