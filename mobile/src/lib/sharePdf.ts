import {Share} from 'react-native';
import * as Print from 'expo-print';
import * as Sharing from 'expo-sharing';

/** Renders HTML to a temporary PDF via expo-print and opens the native share sheet. */
export async function sharePdf(html: string, title: string, options?: {width?: number}): Promise<void> {
  const {uri} = await Print.printToFileAsync({html, ...options});
  if (await Sharing.isAvailableAsync()) {
    await Sharing.shareAsync(uri, {mimeType: 'application/pdf', UTI: 'com.adobe.pdf', dialogTitle: title});
  } else {
    await Share.share({url: uri});
  }
}
