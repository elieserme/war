/**
 * app.json plus what depends on the build: the sign in with Google on iOS (02 §5.7) needs the URL
 * scheme of the iOS client (its id reversed), from EXPO_PUBLIC_GOOGLE_IOS_CLIENT_ID. Without it the
 * plugin stays out and the app shows no Google button on iOS (src/auth/social.ts).
 */
module.exports = ({config}) => {
  const iosClientId = (process.env.EXPO_PUBLIC_GOOGLE_IOS_CLIENT_ID || '').trim();
  if (!iosClientId) return config;
  const iosUrlScheme = `com.googleusercontent.apps.${iosClientId.replace(/\.apps\.googleusercontent\.com$/, '')}`;
  return {...config, plugins: [...(config.plugins ?? []), ['@react-native-google-signin/google-signin', {iosUrlScheme}]]};
};
