/** A message over a form: an error of the API (danger), a warning, or a confirmation (success). */
import React from 'react';

import {Block, Text} from '..';
import {useTheme} from '../../hooks';

export default function Notice({
  message,
  tone = 'danger',
}: {
  message: string | null | undefined;
  tone?: 'danger' | 'warning' | 'success' | 'info';
}) {
  const {colors, sizes} = useTheme();
  if (!message) return null;
  const color = String(colors[tone]);
  return (
    <Block
      flex={0}
      radius={12}
      padding={sizes.s + 4}
      marginBottom={sizes.sm}
      color={`${color}18`}
      style={{borderWidth: 1, borderColor: `${color}38`, borderLeftWidth: 3, borderLeftColor: color}}
      accessibilityRole="alert"
      accessibilityLiveRegion="polite">
      <Text size={13} color={color} semibold>
        {message}
      </Text>
    </Block>
  );
}
