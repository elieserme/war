import {registerRootComponent} from 'expo';

// The background task of the sync is defined before the app (13 §7)
import './src/sync/task';
import App from './App';

registerRootComponent(App);
