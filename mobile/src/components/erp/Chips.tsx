/** A row of choices as chips (a filter, a priority): one is the current, a tap picks another. */
import React from 'react';
import {ScrollView} from 'react-native';

import {Button, Text} from '..';
import {useTheme} from '../../hooks';

export default function Chips<T extends string>({
  options,
  value,
  onChange,
  label,
}: {
  options: {value: T; label: string}[];
  value: T;
  onChange: (value: T) => void;
  /** For the screen readers: what the row picks */
  label?: string;
}) {
  const {colors, gradients, sizes} = useTheme();
  return (
    <ScrollView horizontal showsHorizontalScrollIndicator={false} accessibilityLabel={label} contentContainerStyle={{paddingVertical: sizes.xs}}>
      {options.map((option) => {
        const active = option.value === value;
        return (
          <Button
            key={option.value}
            flex={0}
            radius={sizes.m}
            height={32}
            paddingHorizontal={sizes.sm}
            marginRight={sizes.s}
            gradient={active ? gradients.primary : undefined}
            color={active ? undefined : colors.light}
            onPress={() => onChange(option.value)}
            accessibilityRole="radio"
            accessibilityState={{selected: active}}>
            <Text size={13} semibold white={active}>
              {option.label}
            </Text>
          </Button>
        );
      })}
    </ScrollView>
  );
}
