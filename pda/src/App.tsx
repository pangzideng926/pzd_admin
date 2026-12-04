import { useEffect, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { registerPdaHttpHandlers } from '@/core/pdaHttp';
import { buildLoginRedirectUrl } from '@/core/pdaRedirect';
import HomePage from '@/pages/HomePage';
import InventoryQueryPage from '@/pages/InventoryQueryPage';
import LoginPage from '@/pages/LoginPage';
import MesAndonPage from '@/pages/MesAndonPage';
import MesCompletionWorkPage from '@/pages/MesCompletionWorkPage';
import MesWorkstationPage from '@/pages/MesWorkstationPage';
import PendingQueuePage from '@/pages/PendingQueuePage';
import QualityNcWorkPage from '@/pages/QualityNcWorkPage';
import ScanResolvePage from '@/pages/ScanResolvePage';
import StocktakeWorkPage from '@/pages/StocktakeWorkPage';
import {
  CodeBindPage,
  CodeGenPage,
  CodeMergePage,
  CodeReprintPage,
  CodeSplitPage,
  FqcPage,
  IqcPage,
  IpqcPage,
  MesIssuePage,
  MesReturnPage,
  MovePage,
  OqcPage,
  OtherInPage,
  OtherOutPage,
  PackCheckPage,
  PackPage,
  PickPage,
  PutawayPage,
  ReceivePage,
  ReplenishPage,
  RepackPage,
  SalesReturnPage,
  ScrapPage,
  ShipPage,
  TempPutinPage,
  TransferInPage,
  TransferOutPage,
  UnpackPage,
} from '@/pages/flowPages';
import { FeedbackHost } from '@/ui/feedback';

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
      <Route path="/scan" element={<Navigate to="/q/scan" replace />} />
      <Route path="/q/scan" element={<RequirePdaAuth><ScanResolvePage /></RequirePdaAuth>} />
      <Route path="/work/purchase" element={<Navigate to="/in/receive" replace />} />
      <Route path="/in/receive" element={<RequirePdaAuth><ReceivePage /></RequirePdaAuth>} />
      <Route path="/in/temp-putin" element={<RequirePdaAuth><TempPutinPage /></RequirePdaAuth>} />
      <Route path="/qc/iqc" element={<RequirePdaAuth><IqcPage /></RequirePdaAuth>} />
      <Route path="/work/picking" element={<Navigate to="/out/pick" replace />} />
      <Route path="/out/pick" element={<RequirePdaAuth><PickPage /></RequirePdaAuth>} />
      <Route path="/out/pack-check" element={<RequirePdaAuth><PackCheckPage /></RequirePdaAuth>} />
      <Route path="/work/putaway-replenish" element={<Navigate to="/in/putaway" replace />} />
      <Route path="/in/putaway" element={<RequirePdaAuth><PutawayPage /></RequirePdaAuth>} />
      <Route path="/inv/replenish" element={<RequirePdaAuth><ReplenishPage /></RequirePdaAuth>} />
      <Route path="/work/sales" element={<Navigate to="/out/ship" replace />} />
      <Route path="/out/ship" element={<RequirePdaAuth><ShipPage /></RequirePdaAuth>} />
      <Route path="/in/sales-return" element={<RequirePdaAuth><SalesReturnPage /></RequirePdaAuth>} />
      <Route path="/work/move" element={<Navigate to="/inv/move" replace />} />
      <Route path="/inv/move" element={<RequirePdaAuth><MovePage /></RequirePdaAuth>} />
      <Route path="/inv/transfer-out" element={<RequirePdaAuth><TransferOutPage /></RequirePdaAuth>} />
      <Route path="/inv/transfer-in" element={<RequirePdaAuth><TransferInPage /></RequirePdaAuth>} />
      <Route path="/work/other" element={<Navigate to="/in/other" replace />} />
      <Route path="/in/other" element={<RequirePdaAuth><OtherInPage /></RequirePdaAuth>} />
      <Route path="/out/other" element={<RequirePdaAuth><OtherOutPage /></RequirePdaAuth>} />
      <Route path="/out/scrap" element={<RequirePdaAuth><ScrapPage /></RequirePdaAuth>} />
      <Route path="/work/stocktake" element={<Navigate to="/inv/count" replace />} />
      <Route path="/inv/count" element={<RequirePdaAuth><StocktakeWorkPage /></RequirePdaAuth>} />
      <Route path="/work/barcode" element={<Navigate to="/code/gen" replace />} />
      <Route path="/code/gen" element={<RequirePdaAuth><CodeGenPage /></RequirePdaAuth>} />
      <Route path="/code/reprint" element={<RequirePdaAuth><CodeReprintPage /></RequirePdaAuth>} />
      <Route path="/code/split" element={<RequirePdaAuth><CodeSplitPage /></RequirePdaAuth>} />
      <Route path="/code/merge" element={<RequirePdaAuth><CodeMergePage /></RequirePdaAuth>} />
      <Route path="/code/bind-stock" element={<RequirePdaAuth><CodeBindPage /></RequirePdaAuth>} />
      <Route path="/work/container" element={<Navigate to="/code/pack" replace />} />
      <Route path="/code/pack" element={<RequirePdaAuth><PackPage /></RequirePdaAuth>} />
      <Route path="/code/unpack" element={<RequirePdaAuth><UnpackPage /></RequirePdaAuth>} />
      <Route path="/code/repack" element={<RequirePdaAuth><RepackPage /></RequirePdaAuth>} />
      <Route path="/work/mes" element={<Navigate to="/mes/station" replace />} />
      <Route path="/mes/station" element={<RequirePdaAuth><MesWorkstationPage /></RequirePdaAuth>} />
      <Route path="/work/andon" element={<Navigate to="/mes/andon" replace />} />
      <Route path="/mes/andon" element={<RequirePdaAuth><MesAndonPage /></RequirePdaAuth>} />
      <Route path="/work/mes-materials" element={<Navigate to="/mes/issue" replace />} />
      <Route path="/mes/issue" element={<RequirePdaAuth><MesIssuePage /></RequirePdaAuth>} />
      <Route path="/mes/return" element={<RequirePdaAuth><MesReturnPage /></RequirePdaAuth>} />
      <Route path="/work/mes-completion" element={<Navigate to="/mes/complete" replace />} />
      <Route path="/mes/complete" element={<RequirePdaAuth><MesCompletionWorkPage /></RequirePdaAuth>} />
      <Route path="/work/stage-inspections" element={<Navigate to="/qc/oqc" replace />} />
      <Route path="/qc/ipqc" element={<RequirePdaAuth><IpqcPage /></RequirePdaAuth>} />
      <Route path="/qc/fqc" element={<RequirePdaAuth><FqcPage /></RequirePdaAuth>} />
      <Route path="/qc/oqc" element={<RequirePdaAuth><OqcPage /></RequirePdaAuth>} />
      <Route path="/work/quality-nc" element={<Navigate to="/qc/nc" replace />} />
      <Route path="/qc/nc" element={<RequirePdaAuth><QualityNcWorkPage /></RequirePdaAuth>} />
      <Route path="/query/inventory" element={<Navigate to="/q/stock" replace />} />
      <Route path="/q/stock" element={<RequirePdaAuth><InventoryQueryPage /></RequirePdaAuth>} />
      <Route path="/pending" element={<RequirePdaAuth><PendingQueuePage /></RequirePdaAuth>} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

export default function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <PdaRoutes />
        <FeedbackHost />
      </BrowserRouter>
    </QueryClientProvider>
  );
}
