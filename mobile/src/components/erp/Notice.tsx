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
  return (
    <Block
      flex={0}
      radius={sizes.s}
      padding={sizes.s}
      marginBottom={sizes.sm}
      color={`${String(colors[tone])}1F`}
      accessibilityRole="alert"
      accessibilityLiveRegion="polite">
      <Text size={13} color={colors[tone]} semibold>
        {message}
      </Text>
    </Block>
  );
}
