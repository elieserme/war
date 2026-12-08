import React from 'react';
import {Platform, StyleSheet, Text, TextStyle} from 'react-native';
import {LinearGradient, type LinearGradientProps} from 'expo-linear-gradient';
import RNMaskedView, {MaskedViewProps} from '@react-native-masked-view/masked-view';

import useTheme from '../hooks/useTheme';
import {ITextProps} from '../constants/types';

// Its class type predates the React 19 types; the component itself works
const MaskedView = RNMaskedView as unknown as React.ComponentType<MaskedViewProps>;

const Typography = (props: ITextProps) => {
  const {
    id = 'Text',
    children,
    style,
    center,
    gradient,
    color,
    opacity,
    // predefined colors
    primary,
    secondary,
    tertiary,
    black,
    white,
    gray,
    danger,
    warning,
    success,
    info,
    size,
    bold,
    semibold,
    weight,
    h1,
    h2,
    h3,
    h4,
    h5,
    p,
    font,
    align,
    transform,
    lineHeight,
    position,
    right,
    left,
    top,
    bottom,
    start,
    end,
    marginBottom,
    marginTop,
    marginHorizontal,
    marginVertical,
    marginRight,
    marginLeft,
    paddingBottom,
    paddingTop,
    paddingHorizontal,
    paddingVertical,
    paddingRight,
    paddingLeft,
    ...rest
  } = props;
  const {colors, sizes, lines, fonts} = useTheme();

  const colorIndex = primary
    ? 'primary'
    : secondary
    ? 'secondary'
    : tertiary
    ? 'tertiary'
    : black
    ? 'black'
    : white
    ? 'white'
    : gray
    ? 'gray'
    : danger
    ? 'danger'
    : warning
    ? 'warning'
    : success
    ? 'success'
    : info
    ? 'info'
    : null;
  const textColor = color
    ? color
    : colorIndex
    ? colors?.[colorIndex]
    : undefined;

  // Derive proportional lineHeight whenever custom `size` is set without an explicit `lineHeight`,
  // avoiding oversized 22px lineHeight on 11-12px captions/badges or cramped lineHeight on larger sizes.
  const computedLineHeight =
    lineHeight !== undefined
      ? lineHeight
      : typeof size === 'number'
      ? Math.round(size * 1.38)
      : undefined;

  // Dedicated static OpenSans TTF files encode each weight directly in `fontFamily`.
  // Omitting conflicting `fontWeight` ensures crisp, identical rendering across iOS and Android.
  const textStyles = StyleSheet.flatten([
    style,
    {
      color: colors.text,
      fontSize: sizes.text,
      lineHeight: lines.text,
      fontFamily: fonts.text,
      ...(textColor && {color: textColor}),
      ...(h1 && {
        fontSize: sizes.h1,
        lineHeight: lines.h1,
        fontFamily: fonts.h1,
        letterSpacing: -0.7,
      }),
      ...(h2 && {
        fontSize: sizes.h2,
        lineHeight: lines.h2,
        fontFamily: fonts.h2,
        letterSpacing: -0.5,
      }),
      ...(h3 && {
        fontSize: sizes.h3,
        lineHeight: lines.h3,
        fontFamily: fonts.h3,
        letterSpacing: -0.4,
      }),
      ...(h4 && {
        fontSize: sizes.h4,
        lineHeight: lines.h4,
        fontFamily: fonts.h4,
        letterSpacing: -0.3,
      }),
      ...(h5 && {
        fontSize: sizes.h5,
        lineHeight: lines.h5,
        fontFamily: fonts.h5,
        letterSpacing: -0.2,
      }),
      ...(p && {
        fontSize: sizes.p,
        lineHeight: lines.p,
        fontFamily: fonts.p,
      }),
      ...(marginBottom !== undefined && {marginBottom}),
      ...(marginTop !== undefined && {marginTop}),
      ...(marginHorizontal !== undefined && {marginHorizontal}),
      ...(marginVertical !== undefined && {marginVertical}),
      ...(marginRight !== undefined && {marginRight}),
      ...(marginLeft !== undefined && {marginLeft}),
      ...(paddingBottom !== undefined && {paddingBottom}),
      ...(paddingTop !== undefined && {paddingTop}),
      ...(paddingHorizontal !== undefined && {paddingHorizontal}),
      ...(paddingVertical !== undefined && {paddingVertical}),
      ...(paddingRight !== undefined && {paddingRight}),
      ...(paddingLeft !== undefined && {paddingLeft}),
      ...(center && {textAlign: 'center'}),
      ...(align && {textAlign: align}),
      ...(bold && {fontFamily: fonts.bold}),
      ...(semibold && {fontFamily: fonts.semibold}),
      ...(weight && {fontWeight: weight}),
      ...(transform && {textTransform: transform}),
      ...(font && {fontFamily: font}),
      ...(size !== undefined && {fontSize: size}),
      ...(color && {color}),
      ...(opacity !== undefined && {opacity}),
      ...(computedLineHeight !== undefined && {lineHeight: computedLineHeight}),
      ...(position && {position}),
      ...(right !== undefined && {right}),
      ...(left !== undefined && {left}),
      ...(top !== undefined && {top}),
      ...(bottom !== undefined && {bottom}),
    } as TextStyle,
  ]) as TextStyle;

  /*
   * Calculate gradient height container based on text lineHeight or fontSize
   * add an extra value from marginVertical or marginTop or marginBottom
   */
  const gradientHeight =
    Number(textStyles?.lineHeight || textStyles?.fontSize || 0) +
    Number(
      textStyles?.marginVertical ||
        textStyles?.marginTop ||
        textStyles?.marginBottom ||
        0,
    );

  // generate component testID or accessibilityLabel based on Platform.OS
  const textID =
    Platform.OS === 'android' ? {accessibilityLabel: id} : {testID: id};

  if (gradient) {
    return (
      <MaskedView
        maskElement={
          <Text {...textID} {...rest} style={textStyles}>
            {children}
          </Text>
        }>
        <LinearGradient
          colors={gradient as unknown as LinearGradientProps['colors']}
          end={end || [0.2, 0]}
          start={start || [0, 0]}
          style={{flex: 1, height: gradientHeight, flexWrap: 'wrap'}}
        />
      </MaskedView>
    );
  }

  return (
    <Text {...textID} {...rest} style={textStyles}>
      {children}
    </Text>
  );
};

export default React.memo(Typography);
