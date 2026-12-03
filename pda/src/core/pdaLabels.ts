const DOC_TYPE_LABELS: Record<string, string> = {
  pur_order: '采购订单',
  pur_delivery: '采购送货单',
  pur_receive: '采购暂收单',
  pur_iqc: '来料检验单',
  pur_receipt: '采购入库单',
  pur_temp_receipt: '暂收入库单',
  pur_return: '采购退货单',
  sal_order: '销售订单',
  sal_delivery: '销售发货单',
  sal_return: '销售退货单',
  oth_in_apply: '其他入库申请单',
  oth_in: '其他入库单',
  oth_out_apply: '其他出库申请单',
  oth_out: '其他出库单',
  inv_scrap: '报废单',
  inv_move: '同仓移库单',
  inv_transfer: '仓间调拨单',
  inv_opening: '期初库存单',
  stk_plan: '盘点计划单',
  stk_diff: '盘点差异单',
  stk_adjust: '盘点调整单',
};

const CONTROL_TYPE_LABELS: Record<string, string> = {
  unit: '单品码',
  lot: '批号码',
  item: '品号无码',
};

const FLOW_STATUS_LABELS: Record<string, string> = {
  created: '已生码',
  received: '已暂收',
  in_stock: '在库',
  in_transit: '在途',
  issued: '已出库',
};

const VALID_STATUS_LABELS: Record<string, string> = {
  normal: '正常',
  valid: '正常',
  void: '已作废',
};

const QUALITY_STATUS_LABELS: Record<string, string> = {
  uninspected: '待检',
  qualified: '合格',
  unqualified: '不合格',
  scrapped: '已报废',
};

const INSPECT_MODE_LABELS: Record<string, string> = {
  exempt: '免检',
  required: '抽检',
  strict: '严检',
};

const CONTAINER_STATUS_LABELS: Record<string, string> = {
  empty: '空箱',
  in_use: '使用中',
  disabled: '已停用',
};

const WAREHOUSE_TYPE_LABELS: Record<string, string> = {
  normal: '普通仓',
  scrap: '废品仓',
  virtual: '虚拟仓',
  outsourcing: '委外仓',
};

const BARCODE_ACTION_LABELS: Record<string, string> = {
  generate: '生成条码',
  receive: '暂收登记',
  inspect: '来料检验',
  putaway: '入库上架',
  move: '同仓移库',
  transfer_out: '调拨调出',
  transfer_in: '调拨调入',
  issue: '出库',
  scrap_issue: '报废出库',
  return: '退货入库',
  reprint: '标签补打',
  split: '条码拆分',
  merge: '条码合并',
  replace: '条码换码',
  void: '条码作废',
  pack: '容器装箱',
  unpack: '容器拆箱',
  reverse: '单据冲销',
};

const DOC_STATUS_LABELS: Record<number, string> = {
  0: '草稿',
  1: '已确认',
  2: '已审核',
  3: '已驳回',
  4: '已关闭',
};

const DOC_PROGRESS_LABELS: Record<number, string> = {
  0: '未开始',
  1: '部分执行',
  2: '已完成',
};

function lookup(map: Record<string, string>, code?: string | null, fallback = '-'): string {
  if (!code) return fallback;
  const key = code.trim().toLowerCase();
  return map[key] ?? code;
}

export function formatDocTypeLabel(docType?: string | null): string {
  return lookup(DOC_TYPE_LABELS, docType, '-');
}

export function formatControlTypeLabel(controlType?: string | null): string {
  return lookup(CONTROL_TYPE_LABELS, controlType, '普通');
}

export function formatFlowStatusLabel(status?: string | null): string {
  return lookup(FLOW_STATUS_LABELS, status, '-');
}

export function formatValidStatusLabel(status?: string | null): string {
  return lookup(VALID_STATUS_LABELS, status, '-');
}

export function formatQualityStatusLabel(status?: string | null): string {
  return lookup(QUALITY_STATUS_LABELS, status, '-');
}

export function formatInspectModeLabel(mode?: string | null): string {
  return lookup(INSPECT_MODE_LABELS, mode, '-');
}

export function formatContainerStatusLabel(status?: string | null): string {
  return lookup(CONTAINER_STATUS_LABELS, status, '-');
}

export function formatWarehouseTypeLabel(type?: string | null): string {
  return lookup(WAREHOUSE_TYPE_LABELS, type, '-');
}

export function formatBarcodeActionLabel(action?: string | null): string {
  return lookup(BARCODE_ACTION_LABELS, action, '-');
}

export function formatDocStatusLabel(status?: number | null): string {
  if (status === undefined || status === null) return '-';
  return DOC_STATUS_LABELS[status] ?? '未知状态';
}

export function formatDocProgressLabel(progress?: number | null): string {
  if (progress === undefined || progress === null) return '-';
  return DOC_PROGRESS_LABELS[progress] ?? '未知进度';
}
