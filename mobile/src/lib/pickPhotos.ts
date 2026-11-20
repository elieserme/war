/**
 * Photos of the device for the service orders (07 §10.2.3): the camera or the gallery
 * (expo-image-picker), asking the permission on the first use. A refusal answers no photo.
 */
import * as ImagePicker from 'expo-image-picker';

import type {LocalPhoto} from '../shared/serviceOrder';

export async function pickPhotos(source: 'camera' | 'gallery'): Promise<LocalPhoto[]> {
  const permission = source === 'camera' ? await ImagePicker.requestCameraPermissionsAsync() : await ImagePicker.requestMediaLibraryPermissionsAsync();
  if (!permission.granted) return [];
  const options: ImagePicker.ImagePickerOptions = {mediaTypes: ['images'], quality: 0.9, exif: false};
  const result =
    source === 'camera' ? await ImagePicker.launchCameraAsync(options) : await ImagePicker.launchImageLibraryAsync({...options, allowsMultipleSelection: true, selectionLimit: 10});
  if (result.canceled) return [];
  return result.assets.map((asset) => ({uri: asset.uri, width: asset.width, height: asset.height}));
}
