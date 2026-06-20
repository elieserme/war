import {
  Admin,
  Resource,
} from "react-admin";
import { ColorList } from "./pages/color/color-list";
import { ColorEdit } from "./pages/color/color-edit";
import { ColorShow } from "./pages/color/color-show";
import { ColorCreate } from "./pages/color/color-create";
import { Layout } from "./Layout";
import { dataProvider } from "./dataProvider";
import { ColorLens } from "@mui/icons-material";
import { Homepage } from "./pages/homepage";
import { authProvider } from './authProvider';

export const App = () => (
  <Admin layout={Layout} dataProvider={dataProvider} authProvider={authProvider} dashboard={Homepage}>
    <Resource
      options={{ label: 'Cor' }} 
      name="color"
      icon={ColorLens}
      list={ColorList}
      edit={ColorEdit}
      show={ColorShow}
      create={ColorCreate}
    />
  </Admin>
);
