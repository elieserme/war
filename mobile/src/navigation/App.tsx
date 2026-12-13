/**
 * The root of the navigation (07 §6): the template's fonts, splash screen, status bar and
 * navigation theme; then, by the session, the lock of the biometrics (at the opening, or over the
 * app when it comes back from the background), an invitation opened by its
 * link, the AuthStack (signed out), the choice of company and of store (right after the signin, when
 * there is more than one), or the drawer.
 */
import React, {useEffect} from 'react';
import {Modal, StatusBar} from 'react-native';
import {useFonts} from 'expo-font';
import {NavigationContainer, DefaultTheme} from '@react-navigation/native';
import {createStackNavigator} from '@react-navigation/stack';
import * as SplashScreen from 'expo-splash-screen';

import AuthStack from './AuthStack';
import Menu from './Menu';
import {AcceptInvite, SelectCompany, SelectStore, Unlock} from '../screens';
import {useData, ThemeProvider, TranslationProvider} from '../hooks';
import {useAuth} from '../hooks/useAuth';
import {useInviteLink} from '../hooks/useInviteLink';
import {useStore} from '../hooks/useStore';

// Keep the splash screen while the fonts load and the stored session is checked
SplashScreen.preventAutoHideAsync().catch(() => {});

const Choice = createStackNavigator();

function Root() {
  const {status, choosingCompany} = useAuth();
  const store = useStore();
  const [invite, closeInvite] = useInviteLink();

  if (status === 'locked') return <Unlock />;
  if (invite) return <AcceptInvite token={invite} onClose={closeInvite} />;
  if (status === 'signedOut') return <AuthStack />;
  if (choosingCompany || store.choosing) {
    return (
      <Choice.Navigator screenOptions={{headerShown: false}}>
        {choosingCompany ? (
          <Choice.Screen name="ChooseCompany" component={SelectCompany} />
        ) : (
          <Choice.Screen name="ChooseStore" component={SelectStore} />
        )}
      </Choice.Navigator>
    );
  }
  return <Menu />;
}

export default function AppNavigation() {
  const {isDark, theme} = useData();
  const {status, relocked} = useAuth();
  const {loading: storeLoading} = useStore();

  useEffect(() => {
    StatusBar.setBarStyle(isDark ? 'light-content' : 'dark-content');
  }, [isDark]);

  const [fontsLoaded] = useFonts({
    'OpenSans-Light': theme.assets.OpenSansLight,
    'OpenSans-Regular': theme.assets.OpenSansRegular,
    'OpenSans-SemiBold': theme.assets.OpenSansSemiBold,
    'OpenSans-ExtraBold': theme.assets.OpenSansExtraBold,
    'OpenSans-Bold': theme.assets.OpenSansBold,
  });

  // Signed in, the stores decide between SelectStore and the app: the splash waits for them too
  const ready = fontsLoaded && status !== 'loading' && !(status === 'signedIn' && storeLoading);
  useEffect(() => {
    if (ready) SplashScreen.hideAsync().catch(() => {});
  }, [ready]);

  if (!ready) return null;

  const navigationTheme = {
    ...DefaultTheme,
    dark: isDark,
    colors: {
      ...DefaultTheme.colors,
      border: String(theme.colors.border),
      text: String(theme.colors.text),
      card: String(theme.colors.card),
      primary: String(theme.colors.primary),
      notification: String(theme.colors.primary),
      background: String(theme.colors.background),
    },
  };

  return (
    <TranslationProvider>
      <ThemeProvider theme={theme}>
        <NavigationContainer theme={navigationTheme}>
          <Root />
        </NavigationContainer>
        {/* Locked again on the way back: over the app, which keeps its screens and the cart */}
        <Modal visible={relocked} animationType="fade" onRequestClose={() => undefined}>
          {relocked ? <Unlock /> : null}
        </Modal>
      </ThemeProvider>
    </TranslationProvider>
  );
}
