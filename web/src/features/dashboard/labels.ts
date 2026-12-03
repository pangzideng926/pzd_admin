const TODO_TITLE_LABELS: Record<string, string> = {
  pending_receive: '待收货',
  pending_audit: '待审核',
  pending_transfer_in: '待调入确认',
  pending_iqc: '待检验',
  pending_mrb: '待不合格品评审',
  my_tasks: '待处理任务',
};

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
  stk_plan: '盘点计划单',
  stk_diff: '盘点差异单',
  stk_adjust: '盘点调整单',
  inv_opening: '期初库存单',
  wms_pick_list: '拣货单',
  wms_wave: '波次单',
  wms_replenish_task: '补货任务',
  wms_cycle_count: '循环盘点单',
  mes_work_order: '生产工单',
  mes_prod_issue: '生产领料单',
  mes_prod_return: '生产退料单',
  mes_completion_receipt: '完工入库单',
  mes_andon_call: '安灯呼叫',
  qm_stage_inspection: '阶段检验单',
  qm_nc: '质量异常单',
  qm_capa: '纠正预防措施单',
  qm_nonconforming_review: '不合格品评审',
  sys_task: '协作任务',
  qc_follow: '质检跟进',
  mrb_review: '不合格品评审',
  transfer_in: '调拨调入确认',
  transfer_short_handle: '调拨少收差异处理',
  lc_transition_draft: '推单草稿补全',
};

const STATUS_LABELS: Record<string, string> = {
  draft: '草稿待确认',
  confirmed: '已确认待审',
  audited: '已审核执行中',
  closed: '已关闭',
  open: '待处理',
  in_progress: '处理中',
  pending: '待处理',
  completed: '已完成',
  in_transit: '在途待确认',
  partial_in: '部分调入',
  low_stock: '低库存',
  expiring: '即将到期',
  expired: '已过期',
  overdue: '已超期',
  normal: '正常',
  warning: '预警',
  danger: '紧急',
  released: '已下达',
  paused: '已暂停',
  cancelled: '已取消',
  disposed: '已处置',
  under_review: '评审中',
  acknowledged: '处理中',
  escalated: '已升级',
  resolved: '已解决',
};

const CHANGE_TYPE_LABELS: Record<string, string> = {
  purchase_inbound: '采购入库',
  temp_receive_inbound: '暂收入库',
  inspect_inbound: '检验入库',
  purchase_return_outbound: '采购退货',
  sales_outbound: '销售出库',
  sales_return_inbound: '销售退货',
  other_inbound: '其他入库',
  other_outbound: '其他出库',
  scrap_outbound: '报废出库',
  scrap_transfer_in: '报废转入',
  move_out: '移库调出',
  move_in: '移库调入',
  transfer_out: '调拨出库',
  transfer_in: '调拨入库',
  stocktake_gain: '盘盈入库',
  stocktake_loss: '盘亏出库',
  opening_inbound: '期初入库',
  mes_issue_outbound: '生产领料出库',
  mes_return_inbound: '生产退料入库',
  mes_backflush_outbound: '生产倒扣出库',
  mes_completion_inbound: '完工入库',
};

const CONCLUSION_LABELS: Record<string, string> = {
  pending: '待判定',
  qualified: '合格',
  partial_qualified: '部分合格',
  unqualified: '不合格',
  pass: '合格',
  fail: '不合格',
};

function isRawCodeToken(value: string): boolean {
  return /^[a-z0-9_]+$/i.test(value.trim());
}

export function formatTodoCardTitle(key: string, title?: string | null): string {
  const normalizedKey = key.trim().toLowerCase();
  if (title && !isRawCodeToken(title)) {
    return title;
  }
  const candidate = title?.trim().toLowerCase();
  return (
    (candidate ? TODO_TITLE_LABELS[candidate] : undefined) ||
    TODO_TITLE_LABELS[normalizedKey] ||
    '待办事项'
  );
}

export function formatDocTypeLabel(
  docTypeName?: string | null,
  docType?: string | null,
): string {
  if (docTypeName && !isRawCodeToken(docTypeName)) {
    return docTypeName;
  }
  const byName = docTypeName ? DOC_TYPE_LABELS[docTypeName.trim().toLowerCase()] : undefined;
  if (byName) return byName;

  const byCode = docType ? DOC_TYPE_LABELS[docType.trim().toLowerCase()] : undefined;
  if (byCode) return byCode;

  return '业务单据';
}

export function formatStatusLabel(statusLabel?: string | null): string {
  if (!statusLabel) return '处理中';
  const trimmed = statusLabel.trim();
  if (!isRawCodeToken(trimmed)) {
    return trimmed;
  }
  return STATUS_LABELS[trimmed.toLowerCase()] ?? '处理中';
}

export function formatSummaryText(summary?: string | null): string {
  if (!summary) return '-';
  const trimmed = summary.trim();
  if (isRawCodeToken(trimmed)) {
    const mapped =
      STATUS_LABELS[trimmed.toLowerCase()] ??
      CONCLUSION_LABELS[trimmed.toLowerCase()] ??
      DOC_TYPE_LABELS[trimmed.toLowerCase()];
    if (mapped) {
      return mapped;
    }
  }

  const conclusionPrefix = '当前结论：';
  if (trimmed.startsWith(conclusionPrefix)) {
    const rawConclusion = trimmed.slice(conclusionPrefix.length).trim().toLowerCase();
    const mappedConclusion = CONCLUSION_LABELS[rawConclusion];
    if (mappedConclusion) {
      return `${conclusionPrefix}${mappedConclusion}`;
    }
  }

  return trimmed;
}

export function formatChangeTypeLabel(
  changeTypeName?: string | null,
  changeType?: string | null,
): string {
  if (changeTypeName && !isRawCodeToken(changeTypeName)) {
    return changeTypeName;
  }
  const byName = changeTypeName
    ? CHANGE_TYPE_LABELS[changeTypeName.trim().toLowerCase()]
    : undefined;
  if (byName) return byName;

  const byCode = changeType ? CHANGE_TYPE_LABELS[changeType.trim().toLowerCase()] : undefined;
  if (byCode) return byCode;

  return '其他变动';
}

export function formatDirectionLabel(direction?: string | null): string {
  return direction?.trim().toLowerCase() === 'in' ? '入库' : '出库';
}
