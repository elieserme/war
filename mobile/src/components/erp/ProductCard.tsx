/**
 * The card of a product in the stock search: thumbnail, name, SKU, current price,
 * and a tinted pill badge for store availability.
 */
import React from 'react';

import {Block, Button, Image, Text} from '..';
import {useTheme, useTranslation} from '../../hooks';
import type {Product} from '../../api/types';
import {currentPrice, formatMoney, formatQuantity} from '../../shared/format';

function ProductCard({
  product,
  available,
  onPress,
}: {
  product: Product;
  /** The available quantity in the store; undefined while it loads or without stock.read */
  available: number | undefined;
  /** With the product, so the list gives every card the same function (and memo holds) */
  onPress: (product: Product) => void;
}) {
  const {t} = useTranslation();
  const {assets, colors, sizes} = useTheme();
  const {price, promo} = currentPrice(product);
  const thumb = product.imageThumbUrl ?? product.imageUrl;
  const stocked = product.kind === 'product' && product.controlsStock;
  const inStockColor = String(colors.success);
  const outStockColor = String(colors.danger);

  return (
    <Block card flex={0} marginBottom={sizes.sm} padding={0} overflow="hidden">
      <Button
        row
        flex={0}
        shadow={false}
        justify="flex-start"
        align="stretch"
        onPress={() => onPress(product)}
        accessibilityRole="button"
        accessibilityLabel={product.name}>
        {thumb ? (
          <Image resizeMode="cover" source={{uri: thumb}} width={92} height={92} radius={0} />
        ) : (
          <Block
            flex={0}
            width={92}
            height={92}
            align="center"
            justify="center"
            color={colors.surface}
            style={{borderRightWidth: 1, borderRightColor: colors.border}}>
            <Image source={assets.image} color={colors.muted} radius={0} />
          </Block>
        )}
        <Block paddingHorizontal={sizes.sm} paddingVertical={sizes.s + 2} justify="space-between">
          <Block flex={0}>
            <Text p semibold numberOfLines={2}>
              {product.name}
            </Text>
            <Text size={12} color={colors.muted} numberOfLines={1}>
              {t('product.sku')} {product.sku}
            </Text>
          </Block>
          <Block row flex={0} align="center" justify="space-between" marginTop={sizes.xs}>
            <Text p bold color={promo ? colors.primary : colors.text}>
              {formatMoney(price)}
            </Text>
            {!stocked ? (
              <Block flex={0} radius={999} paddingHorizontal={sizes.s} paddingVertical={2} color={colors.surface}>
                <Text size={11} semibold color={colors.muted}>
                  {product.kind === 'service' ? t('product.service') : t('stock.noControl')}
                </Text>
              </Block>
            ) : available === undefined ? null : available > 0 ? (
              <Block
                flex={0}
                radius={999}
                paddingHorizontal={sizes.s}
                paddingVertical={2}
                color={`${inStockColor}1A`}
                style={{borderWidth: 1, borderColor: `${inStockColor}38`}}>
                <Text size={11} semibold color={inStockColor}>
                  {t('stock.available', {qty: formatQuantity(available)})}
                </Text>
              </Block>
            ) : (
              <Block
                flex={0}
                radius={999}
                paddingHorizontal={sizes.s}
                paddingVertical={2}
                color={`${outStockColor}1A`}
                style={{borderWidth: 1, borderColor: `${outStockColor}38`}}>
                <Text size={11} semibold color={outStockColor}>
                  {t('stock.outOfStock')}
                </Text>
              </Block>
            )}
          </Block>
        </Block>
      </Button>
    </Block>
  );
}

/** A card renders again only when its product or its stock changes: not at every key typed in the search */
export default React.memo(ProductCard);
