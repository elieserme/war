import {
  Admin,
  Resource,
  ListGuesser,
  EditGuesser,
  ShowGuesser,
} from "react-admin";
import { ColorList } from "./pages/color/color-list";
import { ColorEdit } from "./pages/color/color-edit";
import { ColorShow } from "./pages/color/color-show";
import { Layout } from "./Layout";
import { dataProvider } from "./dataProvider";

export const App = () => (
  <Admin layout={Layout} dataProvider={dataProvider}>
    <Resource
      name="color"
      list={ColorList}
      edit={ColorEdit}
      show={ColorShow}
    />
  </Admin>
);
