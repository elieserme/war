module.exports = function (api) {
  api.cache(true);
  // babel-preset-expo adds the worklets plugin of react-native-reanimated 4 by itself
  return {
    presets: ['babel-preset-expo'],
  };
};
