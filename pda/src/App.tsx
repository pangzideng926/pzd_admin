import { useEffect, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { registerPdaHttpHandlers } from '@/core/pdaHttp';
import { buildLoginRedirectUrl } from '@/core/pdaRedirect';
import BarcodeWorkPage from '@/pages/BarcodeWorkPage';
import ContainerWorkPage from '@/pages/ContainerWorkPage';
import HomePage from '@/pages/HomePage';
import InventoryQueryPage from '@/pages/InventoryQueryPage';
import LoginPage from '@/pages/LoginPage';
import MesAndonPage from '@/pages/MesAndonPage';
import MesCompletionWorkPage from '@/pages/MesCompletionWorkPage';
import MesMaterialWorkPage from '@/pages/MesMaterialWorkPage';
import MesWorkstationPage from '@/pages/MesWorkstationPage';
import MoveTransferWorkPage from '@/pages/MoveTransferWorkPage';
import OtherScrapWorkPage from '@/pages/OtherScrapWorkPage';
import PickingWorkPage from '@/pages/PickingWorkPage';
import PurchaseWorkPage from '@/pages/PurchaseWorkPage';
import PutawayReplenishWorkPage from '@/pages/PutawayReplenishWorkPage';
import QualityNcWorkPage from '@/pages/QualityNcWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';
import ScanResolvePage from '@/pages/ScanResolvePage';
import StageInspectionWorkPage from '@/pages/StageInspectionWorkPage';
import StocktakeWorkPage from '@/pages/StocktakeWorkPage';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: false,
      refetchOnWindowFocus: false,
    },
  },
});

function RequirePdaAuth({ children }: { children: ReactNode }) {
  const accessToken = usePdaAuthStore((s) => s.accessToken);
  const location = useLocation();
  if (!accessToken) {
    const fullPath = `${location.pathname}${location.search}${location.hash}`;
    return <Navigate to={buildLoginRedirectUrl(fullPath)} replace />;
  }
  return <>{children}</>;
}

function PdaRoutes() {
  const navigate = useNavigate();

  useEffect(() => {
    registerPdaHttpHandlers({
      onLoginRedirect: (loginUrl) => navigate(loginUrl, { replace: true }),
    });
  }, [navigate]);

  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route
        path="/"
        element={
          <RequirePdaAuth>
            <HomePage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/scan"
        element={
          <RequirePdaAuth>
            <ScanResolvePage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/purchase"
        element={
          <RequirePdaAuth>
            <PurchaseWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/picking"
        element={
          <RequirePdaAuth>
            <PickingWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/putaway-replenish"
        element={
          <RequirePdaAuth>
            <PutawayReplenishWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/sales"
        element={
          <RequirePdaAuth>
            <SalesWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/move"
        element={
          <RequirePdaAuth>
            <MoveTransferWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/other"
        element={
          <RequirePdaAuth>
            <OtherScrapWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/stocktake"
        element={
          <RequirePdaAuth>
            <StocktakeWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/barcode"
        element={
          <RequirePdaAuth>
            <BarcodeWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/container"
        element={
          <RequirePdaAuth>
            <ContainerWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/mes"
        element={
          <RequirePdaAuth>
            <MesWorkstationPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/andon"
        element={
          <RequirePdaAuth>
            <MesAndonPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/mes-materials"
        element={
          <RequirePdaAuth>
            <MesMaterialWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/mes-completion"
        element={
          <RequirePdaAuth>
            <MesCompletionWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/stage-inspections"
        element={
          <RequirePdaAuth>
            <StageInspectionWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/work/quality-nc"
        element={
          <RequirePdaAuth>
            <QualityNcWorkPage />
          </RequirePdaAuth>
        }
      />
      <Route
        path="/query/inventory"
        element={
          <RequirePdaAuth>
            <InventoryQueryPage />
          </RequirePdaAuth>
        }
      />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

export default function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <PdaRoutes />
      </BrowserRouter>
    </QueryClientProvider>
  );
}
