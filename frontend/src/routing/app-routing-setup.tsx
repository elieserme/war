import { Route, Routes, Navigate } from 'react-router';
import { Layout6 } from '@/components/layouts/layout-6';
import { Layout6Page } from '@/pages/layout-6/page';

export function AppRoutingSetup() {
  return (
    <Routes>
      <Route element={<Layout6 />}>
        <Route path="/layout-6" element={<Layout6Page />} />
      </Route>
      <Route path="*" element={<Navigate to="/layout-6" replace />} />
    </Routes>
  );
}
