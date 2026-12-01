/**
 * Keeps the constructor of the Room databases in the release build of Android (android/ is
 * generated, so a rule written there is lost). WorkManager, of expo-background-task, creates its
 * database by reflection: without the rule R8 removes the constructor and the app crashes on
 * launch, in release only.
 */
const fs = require('fs');
const path = require('path');
const {withDangerousMod} = require('expo/config-plugins');

const RULE = '-keep class * extends androidx.room.RoomDatabase { <init>(); }';

module.exports = (config) =>
  withDangerousMod(config, [
    'android',
    (mod) => {
      const file = path.join(mod.modRequest.platformProjectRoot, 'app', 'proguard-rules.pro');
      const rules = fs.readFileSync(file, 'utf8');
      if (!rules.includes(RULE)) fs.writeFileSync(file, `${rules.trimEnd()}\n\n# plugins/withRoomKeepRule.js\n${RULE}\n`);
      return mod;
    },
  ]);
