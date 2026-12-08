/** A row of a list to pick from (a company, a store, a cash account). */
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
    <Block
      card
      flex={0}
      padding={0}
      marginBottom={sizes.s + 4}
      style={current ? {borderColor: colors.primary} : undefined}>
      <Button
        row
        shadow={false}
        align="center"
        justify="space-between"
        paddingHorizontal={sizes.sm}
        paddingVertical={sizes.s + 6}
        disabled={disabled}
        onPress={onPress}
        accessibilityRole="button"
        accessibilityState={{selected: !!current, disabled: !!disabled}}>
        <Block marginRight={sizes.s}>
          <Text p semibold numberOfLines={1}>
            {title}
          </Text>
          {subtitle ? (
            <Text size={12} color={colors.muted} marginTop={2} numberOfLines={1}>
              {subtitle}
            </Text>
          ) : null}
        </Block>
        {current ? (
          <Block
            flex={0}
            row
            align="center"
            radius={999}
            paddingHorizontal={sizes.s + 4}
            paddingVertical={4}
            gradient={gradients.primary}>
            <Text size={12} white semibold>
              {t('choose.current')}
            </Text>
          </Block>
        ) : (
          <Image source={assets.arrow} color={colors.icon} radius={0} height={16} width={9} />
        )}
      </Button>
    </Block>
  );
}
