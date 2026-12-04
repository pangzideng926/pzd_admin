export type ScanFeedbackKind = 'success' | 'error';
export type ErrorFeedbackCategory = 'scan' | 'validation' | 'submit';

export interface ErrorOverlayMeta {
  title: string;
  ariaLabel: string;
  buttonText: string;
}

const NON_SCAN_VALIDATION_GUIDANCE = '请核对页面必填项与单据状态后重新提交。';
const NON_SCAN_SUBMIT_GUIDANCE = '请根据错误提示核对单据状态、库存余量或网络后重试提交。';

const NON_SCAN_MESSAGE_PATTERNS = [
  '请选择',
  '请先',
  '请至少',
  '必须填写',
  '请填写',
  '请输入',
  '必须大于',
  '正整数',
  '不能为负数',
  '不能超过',
  '超出',
  '没有明细',
  '不良原因',
  '报废原因',
  '格式不正确',
  '不能为空',
];

const NON_SCAN_SUBMIT_PATTERNS = [
  '提交失败',
  '审核失败',
  '加载',
  '查询',
  '同步失败',
  '库存不足',
  '可用不足',
  '禁止',
];

const SCAN_ERROR_CODES = new Set([
  'unknown',
  'lot_required',
  'unit_barcode_required',
  'duplicate_container',
  'duplicate_barcode',
  'container_disabled',
  'container_held',
  'empty_container',
  'barcode_void',
  'barcode_held',
  'barcode_flow_status_invalid',
  'material_mismatch',
  'lot_mismatch',
  'barcode_used_in_other_doc',
  'warehouse_disabled',
  'location_disabled',
  'location_frozen',
  'location_mismatch',
  'scan_not_found',
]);

const VALIDATION_ERROR_CODES = new Set(['invalid_qty', 'over_pick']);
const SUBMIT_ERROR_CODES = new Set(['offline', 'gate_rejected', 'over_report']);

/**
 * 推断错误反馈类别，避免表单校验或提单失败被误标为扫码失败告警。
 */
export function inferErrorFeedbackCategory(
  errorCode?: string | null,
  reason?: string | null,
  category?: ErrorFeedbackCategory,
  hasRawValue = false,
  hasCustomGuidance = false,
): ErrorFeedbackCategory {
  if (category) {
    return category;
  }

  const normalizedCode = errorCode?.trim().toLowerCase() ?? '';
  if (hasRawValue || (normalizedCode && SCAN_ERROR_CODES.has(normalizedCode))) {
    return 'scan';
  }
  if (normalizedCode && VALIDATION_ERROR_CODES.has(normalizedCode)) {
    return 'validation';
  }
  if (normalizedCode && SUBMIT_ERROR_CODES.has(normalizedCode)) {
    return 'submit';
  }

  const msg = reason ?? '';
  if (NON_SCAN_MESSAGE_PATTERNS.some((pattern) => msg.includes(pattern))) {
    return 'validation';
  }
  if (NON_SCAN_SUBMIT_PATTERNS.some((pattern) => msg.includes(pattern))) {
    return 'submit';
  }
  if (hasCustomGuidance && !normalizedCode) {
    return 'validation';
  }

  return 'scan';
}

/**
 * 返回全屏告警弹窗的标题、无障碍标签与关闭按钮文案。
 */
export function resolveErrorOverlayMeta(
  category?: ErrorFeedbackCategory,
): ErrorOverlayMeta {
  if (category === 'validation') {
    return {
      title: '校验失败提示',
      ariaLabel: '校验失败提示',
      buttonText: '我知道了，返回修改',
    };
  }
  if (category === 'submit') {
    return {
      title: '提交失败告警',
      ariaLabel: '提交失败告警',
      buttonText: '我知道了',
    };
  }
  return {
    title: '扫码失败告警',
    ariaLabel: '扫码异常提示',
    buttonText: '我知道了，继续扫码',
  };
}

const ERROR_GUIDANCE_BY_CODE: Record<string, string> = {
  unknown:
    '请确认扫码枪输入模式及条码是否已在档案/条码中心维护；无条码物料可通过「无码手填」录入数量。',
  lot_required:
    '该物料为批次管控，请扫描具体批次条码（L-...）或在「选批出库」中选择在库批次。',
  duplicate_container:
    '该容器已在本单扫描列表中，请勿重复扫入同一整箱；如需重扫请先从明细移除。',
  duplicate_barcode:
    '该条码已在已扫明细中，请扫描下一件标签；如需调整请移除后重扫。',
  container_disabled:
    '该容器已停用，请更换可用容器或在容器管理页核实状态。',
  container_held:
    '该容器已被挂起冻结，请联系仓库主管或质检人员解挂后再继续作业。',
  empty_container:
    '该容器为空箱，请先在「容器装拆」装入物料条码，或直接扫描单品/批号标签。',
  barcode_void:
    '该条码已作废，请撕除旧标签；如实物正常请在「条码现场作业」补打或重新生码。',
  barcode_held:
    '该条码当前处于挂起状态，请先完成解除挂起后再扫描过账。',
  barcode_flow_status_invalid:
    '条码流转状态与当前作业不符，请确认是否选错作业页签，或误扫了未入库/已出库条码。',
  material_mismatch:
    '所扫物料不在当前单据待办行中，请核对实物编码与单据明细，或切换对应业务单据。',
  lot_mismatch:
    '条码批次号与单据要求不一致，请核对标签批号或联系计划员确认。',
  barcode_used_in_other_doc:
    '该条码已被其他未完成单据占用，请先提交或作废原草稿单据后再试。',
  warehouse_disabled:
    '该仓库已停用，请改扫其他启用中的仓库条码或通过下拉框选择。',
  location_disabled:
    '该库位已停用，请更换其他可用库位条码或联系管理员启用。',
  location_frozen:
    '该库位已冻结（可能正在盘点或锁定中），请改放或扫入其他未冻结库位。',
  gate_rejected:
    '单据业务门禁校验未通过，请根据错误原因核对余量、库位归属或单据状态后重试。',
  location_mismatch:
    '所扫库位与当前推荐拣货库位不一致，请移动至提示的动线库位后再扫描确认。',
  over_pick:
    '拣货数量超过当前明细行剩余待拣数量，请核对实物后重新输入。',
};

/**
 * 根据服务端 errorCode、失败提示与错误分类自动生成现场可执行的中文处理建议。
 */
export function resolveScanErrorGuidance(
  errorCode?: string | null,
  reason?: string | null,
  category?: ErrorFeedbackCategory,
  hasRawValue = false,
): string {
  const effectiveCategory = inferErrorFeedbackCategory(
    errorCode,
    reason,
    category,
    hasRawValue,
    false,
  );
  if (category === 'validation' || (!category && effectiveCategory === 'validation')) {
    return NON_SCAN_VALIDATION_GUIDANCE;
  }
  if (category === 'submit' || (!category && effectiveCategory === 'submit')) {
    return NON_SCAN_SUBMIT_GUIDANCE;
  }

  const normalizedCode = errorCode?.trim().toLowerCase();
  if (normalizedCode && ERROR_GUIDANCE_BY_CODE[normalizedCode]) {
    return ERROR_GUIDANCE_BY_CODE[normalizedCode];
  }

  const msg = reason ?? '';

  if (msg.includes('冻结')) {
    return ERROR_GUIDANCE_BY_CODE.location_frozen;
  }
  if (msg.includes('作废')) {
    return ERROR_GUIDANCE_BY_CODE.barcode_void;
  }
  if (msg.includes('挂起')) {
    return ERROR_GUIDANCE_BY_CODE.barcode_held;
  }
  if (msg.includes('物料不符') || msg.includes('不一致')) {
    return ERROR_GUIDANCE_BY_CODE.material_mismatch;
  }
  if (msg.includes('重复') || msg.includes('已在') || msg.includes('只能扫入一次')) {
    return ERROR_GUIDANCE_BY_CODE.duplicate_barcode;
  }
  if (msg.includes('尚未入库') || msg.includes('已出库') || msg.includes('流转')) {
    return ERROR_GUIDANCE_BY_CODE.barcode_flow_status_invalid;
  }
  if (msg.includes('未识别')) {
    return ERROR_GUIDANCE_BY_CODE.unknown;
  }
  if (msg.includes('待作业单据') || msg.includes('盘点计划')) {
    return '请先点击列表中的待作业单据，或直接扫描单据号条码自动选中单据。';
  }
  return '请核对所扫条码、当前所选单据及目标仓库/库位是否正确，排除异常后点击继续扫码。';
}

let sharedAudioCtx: AudioContext | null = null;

function getAudioContext(): AudioContext | null {
  if (typeof window === 'undefined') {
    return null;
  }
  try {
    const AudioCtx =
      window.AudioContext ??
      (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!AudioCtx) {
      return null;
    }
    if (!sharedAudioCtx || sharedAudioCtx.state === 'closed') {
      sharedAudioCtx = new AudioCtx();
    }
    if (sharedAudioCtx.state === 'suspended') {
      void sharedAudioCtx.resume().catch(() => {});
    }
    return sharedAudioCtx;
  } catch {
    return null;
  }
}

function scheduleTone(
  ctx: AudioContext,
  freq: number,
  startOffsetSec: number,
  durationSec: number,
  waveType: OscillatorType,
  peakGain: number,
) {
  const now = ctx.currentTime + startOffsetSec;
  const osc = ctx.createOscillator();
  const gain = ctx.createGain();
  osc.type = waveType;
  osc.frequency.setValueAtTime(freq, now);
  gain.gain.setValueAtTime(0.001, now);
  gain.gain.exponentialRampToValueAtTime(peakGain, now + 0.01);
  gain.gain.exponentialRampToValueAtTime(0.001, now + durationSec);
  osc.connect(gain);
  gain.connect(ctx.destination);
  osc.start(now);
  osc.stop(now + durationSec + 0.01);
}

/**
 * 播放扫码声光震动反馈：
 * - 成功：清脆高音短哔声 (1046Hz) + 短震动 45ms
 * - 失败：低沉双蜂鸣告警 (260Hz -> 190Hz) + 长震动模式 [120, 60, 180, 60, 180]
 */
export function playScanFeedback(type: ScanFeedbackKind): void {
  if (typeof navigator !== 'undefined' && typeof navigator.vibrate === 'function') {
    try {
      navigator.vibrate(type === 'success' ? 45 : [120, 60, 180, 60, 180]);
    } catch {
      // 忽略无震动硬件环境异常
    }
  }

  const ctx = getAudioContext();
  if (!ctx) {
    return;
  }

  try {
    if (type === 'success') {
      scheduleTone(ctx, 1046, 0, 0.09, 'sine', 0.16);
    } else {
      scheduleTone(ctx, 260, 0, 0.14, 'triangle', 0.24);
      scheduleTone(ctx, 190, 0.16, 0.2, 'sawtooth', 0.22);
    }
  } catch {
    // 忽略浏览器音频自动播放策略拒绝异常
  }
}
