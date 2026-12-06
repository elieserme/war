/** A row of choices as chips (a filter, a priority): one is the current, a tap picks another. */
import React from 'react';
import {ScrollView, StyleSheet, TouchableOpacity, View} from 'react-native';
import {LinearGradient, type LinearGradientProps} from 'expo-linear-gradient';

import {Text} from '..';
import {useData, useTheme} from '../../hooks';

const HEIGHT = 32;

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
  const {isDark} = useData();
  // Drawn here, not with Button: its gradient repeats the padding and the margin of the button
  // inside it (uneven gaps), and its minimum height is 48. The others are a quiet tint of the
  // background with the text of the theme (colors.light stays light in the dark theme).
  const idle = {
    backgroundColor: isDark ? 'rgba(255,255,255,0.08)' : colors.light,
    borderColor: isDark ? 'rgba(255,255,255,0.16)' : 'transparent',
  };
  return (
    <ScrollView
      horizontal
      showsHorizontalScrollIndicator={false}
      accessibilityLabel={label}
      contentContainerStyle={{paddingVertical: sizes.xs, gap: sizes.s}}>
      {options.map((option) => {
        const active = option.value === value;
        const content = (
          <Text size={13} lineHeight={16} semibold white={active} color={active ? undefined : colors.text}>
            {option.label}
          </Text>
        );
        return (
          <TouchableOpacity
            key={option.value}
            activeOpacity={0.7}
            onPress={() => onChange(option.value)}
            accessibilityRole="radio"
            accessibilityState={{selected: active}}>
            {active ? (
              <LinearGradient
                style={[styles.chip, {paddingHorizontal: sizes.sm}]}
                colors={gradients.primary as unknown as LinearGradientProps['colors']}
                start={[0, 1]}
                end={[1, 0]}>
                {content}
              </LinearGradient>
            ) : (
              <View style={[styles.chip, styles.idle, idle, {paddingHorizontal: sizes.sm}]}>{content}</View>
            )}
          </TouchableOpacity>
        );
      })}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  chip: {height: HEIGHT, borderRadius: HEIGHT / 2, alignItems: 'center', justifyContent: 'center'},
  idle: {borderWidth: StyleSheet.hairlineWidth},
});
