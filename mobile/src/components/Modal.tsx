import React from 'react';
import {StyleSheet, Modal as RNModal, ViewStyle, Platform} from 'react-native';

import {useTheme} from '../hooks/';
import {IModalProps} from '../constants/types';

import Block from './Block';
import Button from './Button';
import Image from './Image';

const Modal = ({
  id = 'Modal',
  children,
  style,
  onRequestClose,
  ...props
}: IModalProps) => {
  const {assets, colors, sizes} = useTheme();
  const modalStyles = StyleSheet.flatten([style, {}]) as ViewStyle;

  // generate component testID or accessibilityLabel based on Platform.OS
  const modalID =
    Platform.OS === 'android' ? {accessibilityLabel: id} : {testID: id};

  return (
    <RNModal
      {...modalID}
      {...props}
      transparent
      style={modalStyles}
      animationType="slide"
      onRequestClose={onRequestClose}>
      <Block justify="flex-end" color={colors.overlay}>
        <Block
          safe
          flex={0}
          color="#181D26"
          style={{
            borderTopLeftRadius: 24,
            borderTopRightRadius: 24,
            borderTopWidth: 1,
            borderColor: '#2A333E',
          }}>
          <Block flex={0} align="center" paddingTop={10} paddingBottom={4}>
            <Block flex={0} width={36} height={4} radius={2} color="rgba(255,255,255,0.22)" />
          </Block>
          <Button
            shadow={false}
            top={10}
            right={12}
            width={36}
            height={36}
            radius={18}
            color="rgba(255,255,255,0.08)"
            position="absolute"
            onPress={() => onRequestClose?.(undefined as never)}>
            <Image source={assets.close} color={colors.white} width={12} height={12} radius={0} />
          </Button>
          <Block
            flex={0}
            marginTop={sizes.m}
            paddingHorizontal={sizes.padding}
            paddingBottom={sizes.m}>
            {children}
          </Block>
        </Block>
      </Block>
    </RNModal>
  );
};

export default React.memo(Modal);
