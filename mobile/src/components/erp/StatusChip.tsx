/** The status of a service order as a small colored label. */
import React from 'react';

import {Block, Text} from '..';
import {useTheme} from '../../hooks';
import type {ServiceOrderStatus} from '../../api/types';
import {STATUS_LABEL, STATUS_TONE} from '../../shared/serviceOrder';

export default function StatusChip({status}: {status: ServiceOrderStatus}) {
  const {colors, sizes} = useTheme();
  const color = String(colors[STATUS_TONE[status]] ?? colors.gray);
  return (
    <Block flex={0} radius={sizes.s} paddingHorizontal={sizes.s} paddingVertical={2} color={`${color}1F`}>
      <Text size={12} semibold color={color}>
        {STATUS_LABEL[status]}
      </Text>
    </Block>
  );
}
