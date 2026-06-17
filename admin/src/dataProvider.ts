import simpleRestProvider from "ra-data-simple-rest";
import { fetchUtils } from 'react-admin';

const httpClient = (url: string, options: any = {}) => {
    if (!options.headers) {
        options.headers = new Headers({ Accept: 'application/json' });
    }
    
    // Assuming you store your auth details (including token) in localStorage
    const auth = localStorage.getItem('auth');
    if (auth) {
        options.headers.set('Authorization', `Bearer ${auth}`);
    }
    console.log(options.headers);
    return fetchUtils.fetchJson(url, options);
};

export const dataProvider = simpleRestProvider(
  import.meta.env.VITE_SIMPLE_REST_URL, httpClient
);
