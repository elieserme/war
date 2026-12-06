/**
 * Lets the Android build work on Windows despite its 260 characters per path (android/ is
 * generated, so a fix written there is lost). The C++ objects of the native modules
 * (reanimated, worklets, gesture-handler...) are built under paths longer than that:
 *
 * - their CMake build folders go to C:/rnb/<module>, short, instead of under node_modules;
 * - CMake hashes the long object paths that are left (the codegen of the libraries, built in
 *   the app). It hashes only when the object's folder plus the hash and the file name fit under
 *   CMAKE_OBJECT_PATH_MAX: the object folders of the app's codegen are ~130 characters, so 128
 *   never hashed them (react-native-gesture-handler's shared/shadowNodes reached 324); 240
 *   stays under the 260.
 *
 * Only on Windows (the block checks os.name); a tagged block of android/build.gradle, replaced
 * on every prebuild.
 */
const {withProjectBuildGradle} = require('expo/config-plugins');

const BLOCK = `// Windows: the C++ objects of the native modules go past the 260 characters of a path
// (plugins/withWindowsNativeBuild.js)
if (System.getProperty('os.name').toLowerCase().contains('windows')) {
  subprojects { sub ->
    ['com.android.library', 'com.android.application'].each { id ->
      sub.pluginManager.withPlugin(id) {
        sub.android.externalNativeBuild.cmake.buildStagingDirectory = new File("C:/rnb/\${sub.name}")
        sub.android.defaultConfig.externalNativeBuild.cmake.arguments("-DCMAKE_OBJECT_PATH_MAX=240")
      }
    }
  }
}`;

const BEGIN = '// @generated begin windows-native-build (plugins/withWindowsNativeBuild.js)';
const END = '// @generated end windows-native-build';
// Before the root plugins of Expo and React Native, as the subprojects are configured
const ANCHOR = 'apply plugin: "expo-root-project"';

module.exports = (config) =>
  withProjectBuildGradle(config, (mod) => {
    if (mod.modResults.language !== 'groovy') throw new Error('withWindowsNativeBuild: android/build.gradle is not Groovy');
    const tagged = `${BEGIN}\n${BLOCK}\n${END}`;
    let contents = mod.modResults.contents;
    const begin = contents.indexOf(BEGIN);
    if (begin >= 0) {
      // Already there (a prebuild of an existing android/): replaced, as the block may have changed
      const end = contents.indexOf(END, begin);
      contents = contents.slice(0, begin) + tagged + contents.slice(end + END.length);
    } else {
      const at = contents.indexOf(ANCHOR);
      if (at < 0) throw new Error(`withWindowsNativeBuild: no ${ANCHOR} in android/build.gradle`);
      contents = `${contents.slice(0, at)}${tagged}\n\n${contents.slice(at)}`;
    }
    mod.modResults.contents = contents;
    return mod;
  });
