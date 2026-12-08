import BarcodeWorkPage from '@/pages/BarcodeWorkPage';
import ContainerWorkPage from '@/pages/ContainerWorkPage';
import MesMaterialWorkPage from '@/pages/MesMaterialWorkPage';
import MoveTransferWorkPage from '@/pages/MoveTransferWorkPage';
import OtherScrapWorkPage from '@/pages/OtherScrapWorkPage';
import PickingWorkPage from '@/pages/PickingWorkPage';
import PurchaseWorkPage from '@/pages/PurchaseWorkPage';
import PutawayReplenishWorkPage from '@/pages/PutawayReplenishWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';
import StageInspectionWorkPage from '@/pages/StageInspectionWorkPage';

export function ReceivePage() {
  return (
    <PurchaseWorkPage
      lockedModes={['pur_receipt', 'pur_receive']}
      title="采购收货"
      pageKey="in-receive"
    />
  );
}

export function TempPutinPage() {
  return <PurchaseWorkPage lockedModes={['pur_temp_receipt']} title="暂收入库" pageKey="in-temp-putin" />;
}

export function IqcPage() {
  return <PurchaseWorkPage lockedModes={['pur_iqc']} title="来料检验" pageKey="qc-iqc" />;
}

export function PutawayPage() {
  return <PutawayReplenishWorkPage lockedMode="putaway" title="上架" pageKey="in-putaway" />;
}

export function ReplenishPage() {
  return <PutawayReplenishWorkPage lockedMode="replenishment" title="补货" pageKey="inv-replenish" />;
}

export function ShipPage() {
  return <SalesWorkPage lockedModes={['order_ship', 'delivery_exec']} title="销售发货" pageKey="out-ship" />;
}

export function SalesReturnPage() {
  return <SalesWorkPage lockedModes={['sal_return']} title="销售退货" pageKey="in-sales-return" />;
}

export function PickPage() {
  return <PickingWorkPage lockedMode="pick" title="拣货" pageKey="out-pick" />;
}

export function PackCheckPage() {
  return <PickingWorkPage lockedMode="pack" title="复核打包" pageKey="out-pack-check" />;
}

export function MovePage() {
  return <MoveTransferWorkPage lockedMode="inv_move" title="同仓移库" pageKey="inv-move" />;
}

export function TransferOutPage() {
  return <MoveTransferWorkPage lockedMode="transfer_out" title="调拨出" pageKey="inv-transfer-out" />;
}

export function TransferInPage() {
  return <MoveTransferWorkPage lockedMode="transfer_in" title="调拨入" pageKey="inv-transfer-in" />;
}

export function OtherInPage() {
  return <OtherScrapWorkPage lockedMode="oth_in" title="其他入库" pageKey="in-other" />;
}

export function OtherOutPage() {
  return <OtherScrapWorkPage lockedMode="oth_out" title="其他出库" pageKey="out-other" />;
}

export function ScrapPage() {
  return <OtherScrapWorkPage lockedMode="inv_scrap" title="报废" pageKey="out-scrap" />;
}

export function CodeGenPage() {
  return <BarcodeWorkPage lockedTab="generate" title="条码生成" pageKey="code-gen" />;
}

export function CodeReprintPage() {
  return <BarcodeWorkPage lockedTab="reprint" title="补打" pageKey="code-reprint" />;
}

export function CodeSplitPage() {
  return <BarcodeWorkPage lockedTab="split" title="拆分" pageKey="code-split" />;
}

export function CodeMergePage() {
  return <BarcodeWorkPage lockedTab="merge" title="合并" pageKey="code-merge" />;
}

export function CodeBindPage() {
  return <BarcodeWorkPage lockedTab="bindInStock" title="补码绑定" pageKey="code-bind-stock" />;
}

export function PackPage() {
  return <ContainerWorkPage lockedTab="pack" title="装箱" pageKey="code-pack" />;
}

export function UnpackPage() {
  return <ContainerWorkPage lockedTab="unpack" title="拆箱" pageKey="code-unpack" />;
}

export function RepackPage() {
  return <ContainerWorkPage lockedTab="transfer" title="转箱" pageKey="code-repack" />;
}

export function MesIssuePage() {
  return <MesMaterialWorkPage lockedMode="issue" title="工单领料" pageKey="mes-issue" />;
}

export function MesReturnPage() {
  return <MesMaterialWorkPage lockedMode="return" title="补料/退料" pageKey="mes-return" />;
}

export function IpqcPage() {
  return <StageInspectionWorkPage lockedStage="IPQC" title="过程检验" pageKey="qc-ipqc" />;
}

export function FqcPage() {
  return <StageInspectionWorkPage lockedStage="FQC" title="完工检验" pageKey="qc-fqc" />;
}

export function OqcPage() {
  return <StageInspectionWorkPage lockedStage="OQC" title="出货检验" pageKey="qc-oqc" />;
}
