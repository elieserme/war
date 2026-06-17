import { Admin } from "@/components/admin";
import { Resource } from 'ra-core';
// import { ListGuesser } from './components/list-guesser';
import { ColorList } from "./colors/ColorList";
import simpleRestProvider from 'ra-data-simple-rest';

const dataProvider = simpleRestProvider('http://localhost:8080/v1');

const App = () => <Admin dataProvider={dataProvider}>
    <Resource name="color" list={ ColorList }/>
    </Admin>;

export default App;