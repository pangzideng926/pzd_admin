/**
 * 低代码 JSON Logic 规则引擎与自定义运算符实现
 * 纯 TypeScript 模块，禁止引入 UI 框架或浏览器全局对象
 */
import jsonLogic from 'json-logic-js';
import type {
  Field,
  JsonLogic,
  PageConfig,
  Rule,
  RuleLevel,
  RuleScope,
  RuleStage,
  RuleTrigger,
} from './pageConfigTypes';

/** 规则求值数据记录类型 */
export type RuleDataRecord = Record<string, unknown>;

/** 明细表行数据集合映射 */
export type RuleDetailsMap = Record<string, RuleDataRecord[]>;

/** 规则求值扩展上下文参数（Spec §7.5） */
export interface RuleEvalContextOptions {
  /** 弹窗引用记录快照（键为本页字段编码，值为来源记录字段字典） */
  ref?: Record<string, RuleDataRecord>;
  /** 参数中心快照（支持嵌套结构与带点平铺键如 'po.max_discount'） */
  param?: Record<string, unknown>;
  /** 当前操作用户上下文（id / account / name / orgId / tenantId / roles 等） */
  user?: RuleDataRecord;
  /** 当天日期覆盖（YYYY-MM-DD） */
  today?: string;
  /** 按明细编码与行数据动态解析该行专属规则上下文（如各行各自的 ref.<material_id>.*） */
  resolveDetailRowContext?: (
    detailCode: string,
    row: RuleDataRecord,
    rowIndex: number,
  ) => RuleEvalContextOptions;
}

/** 变量引用分类 */
export type LogicVarRefKind = 'var' | 'sum' | 'count';

/** 带运算符来源的变量引用信息 */
export interface LogicVarRef {
  ref: string;
  kind: LogicVarRefKind;
}

/** 校验规则触发后的错误条目 */
export interface ValidateRuleViolation {
  ruleId: string;
  scope: RuleScope;
  rowIndex?: number;
  message: string;
  trigger: RuleTrigger;
  level: RuleLevel;
  field?: string;
}

/** 校验规则执行选项 */
export interface EvaluateValidateOptions {
  trigger?: RuleTrigger;
  stage?: RuleStage;
  context?: RuleEvalContextOptions;
}

/** today() 运算符的日期提供器函数类型 */
export type TodayProvider = () => string;

const DEFAULT_TODAY_PROVIDER: TodayProvider = () => new Date().toISOString().slice(0, 10);
let currentTodayProvider: TodayProvider = DEFAULT_TODAY_PROVIDER;

const RESERVED_CONTEXT_ROOTS: ReadonlySet<string> = new Set([
  'head',
  'header',
  'details',
  'line',
  'ref',
  'param',
  'user',
  'today',
]);

/**
 * 配置 today() 运算符的日期提供器（主要用于测试确定性控制）
 * 传入 null 或 undefined 时恢复默认 UTC 日期（YYYY-MM-DD）
 */
export function setTodayProvider(provider?: TodayProvider | null): void {
  currentTodayProvider = provider ?? DEFAULT_TODAY_PROVIDER;
}

interface DecimalParts {
  sign: 1 | -1;
  digits: string;
  scale: number;
}

const NUMERIC_STRING_REGEX = /^[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$/;

function parseDecimalParts(value: unknown): DecimalParts | null {
  let raw: string;
  if (typeof value === 'number') {
    if (!Number.isFinite(value)) {
      return null;
    }
    raw = value.toString();
  } else if (typeof value === 'string') {
    const trimmed = value.trim();
    if (trimmed.length === 0 || !NUMERIC_STRING_REGEX.test(trimmed)) {
      return null;
    }
    raw = trimmed;
  } else {
    return null;
  }

  let sign: 1 | -1 = 1;
  if (raw.startsWith('-')) {
    sign = -1;
    raw = raw.slice(1);
  } else if (raw.startsWith('+')) {
    raw = raw.slice(1);
  }

  const [mantissa, expPart] = raw.toLowerCase().split('e');
  const exp = expPart !== undefined ? Number.parseInt(expPart, 10) : 0;
  if (!Number.isFinite(exp)) {
    return null;
  }

  const dotIdx = mantissa.indexOf('.');
  const intPart = dotIdx >= 0 ? mantissa.slice(0, dotIdx) : mantissa;
  const fracPart = dotIdx >= 0 ? mantissa.slice(dotIdx + 1) : '';
  let digits = `${intPart}${fracPart}`;
  let scale = fracPart.length - exp;

  if (scale < 0) {
    digits = `${digits}${'0'.repeat(-scale)}`;
    scale = 0;
  }

  // 归一化全零数字，避免产生 -0
  if (/^0*$/.test(digits)) {
    return { sign: 1, digits: '0', scale: 0 };
  }

  return { sign, digits, scale };
}

function formatBigIntDecimal(value: bigint, scale: number): string {
  if (scale <= 0) {
    return value.toString();
  }
  const padded = value.toString().padStart(scale + 1, '0');
  const split = padded.length - scale;
  return `${padded.slice(0, split)}.${padded.slice(split)}`;
}

/**
 * 远离零的十进制高精度半值舍入（对齐 .NET MidpointRounding.AwayFromZero）
 * 空值或 NaN 返回 0，默认保留 0 位小数
 */
export function roundHalfAwayFromZero(value: unknown, digits?: unknown): number {
  const parsed = parseDecimalParts(value);
  if (!parsed) {
    return 0;
  }

  let n = 0;
  if (digits !== undefined && digits !== null && digits !== '') {
    const numDigits = Number(digits);
    if (Number.isFinite(numDigits)) {
      n = Math.max(0, Math.min(20, Math.trunc(numDigits)));
    }
  }

  const { sign, digits: rawDigits, scale } = parsed;
  if (scale <= n) {
    const val = BigInt(rawDigits);
    if (val === 0n) {
      return 0;
    }
    return Number(`${sign < 0 ? '-' : ''}${formatBigIntDecimal(val, scale)}`);
  }

  const dropCount = scale - n;
  const padded = rawDigits.padStart(dropCount + 1, '0');
  const splitIdx = padded.length - dropCount;
  let kept = BigInt(padded.slice(0, splitIdx));
  const roundDigit = Number(padded[splitIdx]);

  if (roundDigit >= 5) {
    kept += 1n;
  }

  if (kept === 0n) {
    return 0;
  }

  return Number(`${sign < 0 ? '-' : ''}${formatBigIntDecimal(kept, n)}`);
}

function formatSignedBigIntDecimal(total: bigint, scale: number): number {
  if (total === 0n) {
    return 0;
  }
  const isNeg = total < 0n;
  const absTotal = isNeg ? -total : total;
  return Number(`${isNeg ? '-' : ''}${formatBigIntDecimal(absTotal, scale)}`);
}

/**
 * 使用 BigInt 定点缩放进行十进制求和，消除 IEEE-754 浮点误差（如 0.1 + 0.2 === 0.3）
 */
function sumDecimalValues(values: unknown[]): number {
  const parsedList: DecimalParts[] = [];
  let maxScale = 0;

  for (const val of values) {
    const parsed = parseDecimalParts(val);
    if (parsed) {
      parsedList.push(parsed);
      if (parsed.scale > maxScale) {
        maxScale = parsed.scale;
      }
    }
  }

  if (parsedList.length === 0) {
    return 0;
  }

  let total = 0n;
  for (const { sign, digits, scale } of parsedList) {
    const scaled = BigInt(digits) * 10n ** BigInt(maxScale - scale);
    total += sign < 0 ? -scaled : scaled;
  }

  return formatSignedBigIntDecimal(total, maxScale);
}

function toBigIntParts(value: unknown): { val: bigint; scale: number } | null {
  const parsed = parseDecimalParts(value === null || value === undefined ? 0 : value);
  if (!parsed) {
    return null;
  }
  const raw = BigInt(parsed.digits);
  return {
    val: parsed.sign < 0 ? -raw : raw,
    scale: parsed.scale,
  };
}

function subDecimalValues(a: unknown, b: unknown): number {
  const pa = toBigIntParts(a);
  const pb = toBigIntParts(b);
  if (!pa || !pb) {
    return Number(a) - Number(b);
  }
  const maxScale = Math.max(pa.scale, pb.scale);
  const left = pa.val * 10n ** BigInt(maxScale - pa.scale);
  const right = pb.val * 10n ** BigInt(maxScale - pb.scale);
  return formatSignedBigIntDecimal(left - right, maxScale);
}

function mulDecimalValues(values: unknown[]): number {
  if (values.length === 0) {
    return 0;
  }
  let acc = 1n;
  let totalScale = 0;
  for (const item of values) {
    const part = toBigIntParts(item);
    if (!part) {
      return Number.NaN;
    }
    acc *= part.val;
    totalScale += part.scale;
  }
  return formatSignedBigIntDecimal(acc, totalScale);
}

function divDecimalValues(a: unknown, b: unknown): number {
  const pa = toBigIntParts(a);
  const pb = toBigIntParts(b);
  if (!pa || !pb) {
    return Number(a) / Number(b);
  }
  if (pb.val === 0n) {
    return Number(a) / 0;
  }
  // 将被除数对齐并放大 18 位十进制小数再整除，避免 0.3 / 0.1 浮点误差
  const precision = 18;
  const maxScale = Math.max(pa.scale, pb.scale);
  const numerator = pa.val * 10n ** BigInt(maxScale - pa.scale + precision);
  const denominator = pb.val * 10n ** BigInt(maxScale - pb.scale);
  return formatSignedBigIntDecimal(numerator / denominator, precision);
}

function isPlainRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function resolveDetailRows(data: unknown, rawDetailCode: string): unknown[] {
  if (!isPlainRecord(data) || rawDetailCode.length === 0) {
    return [];
  }
  const detailsContainer = data.details;
  if (isPlainRecord(detailsContainer) && Array.isArray(detailsContainer[rawDetailCode])) {
    return detailsContainer[rawDetailCode] as unknown[];
  }
  if (Array.isArray(data[rawDetailCode])) {
    return data[rawDetailCode] as unknown[];
  }
  return [];
}

function registerCustomOperations(): void {
  // 覆盖四则运算以消除 IEEE-754 浮点误差（与后端 .NET decimal 对齐）
  jsonLogic.add_operation('+', (...args: unknown[]) => {
    if (args.length === 0) {
      return 0;
    }
    if (args.length === 1) {
      const parsed = toBigIntParts(args[0]);
      return parsed ? formatSignedBigIntDecimal(parsed.val, parsed.scale) : Number(args[0]);
    }
    return sumDecimalValues(args);
  });

  jsonLogic.add_operation('-', (...args: unknown[]) => {
    if (args.length === 0) {
      return 0;
    }
    if (args.length === 1) {
      const parsed = toBigIntParts(args[0]);
      return parsed ? formatSignedBigIntDecimal(-parsed.val, parsed.scale) : -Number(args[0]);
    }
    return subDecimalValues(args[0], args[1]);
  });

  jsonLogic.add_operation('*', (...args: unknown[]) => mulDecimalValues(args));

  jsonLogic.add_operation('/', (a: unknown, b: unknown) => divDecimalValues(a, b));

  jsonLogic.add_operation('round', (value: unknown, digits?: unknown) =>
    roundHalfAwayFromZero(value, digits),
  );

  jsonLogic.add_operation('sum', function (this: unknown, ...args: unknown[]) {
    if (args.length === 0) {
      return 0;
    }
    if (args.length === 1) {
      const first = args[0];
      if (typeof first === 'string') {
        const normalized = first.startsWith('details.')
          ? first.slice('details.'.length)
          : first;
        const dotIdx = normalized.indexOf('.');
        if (dotIdx <= 0 || dotIdx === normalized.length - 1) {
          return 0;
        }
        const detailCode = normalized.slice(0, dotIdx);
        const fieldCode = normalized.slice(dotIdx + 1);
        if (fieldCode.includes('.')) {
          return 0;
        }
        const rows = resolveDetailRows(this, detailCode);
        const values = rows.map((row) => (isPlainRecord(row) ? row[fieldCode] : undefined));
        return sumDecimalValues(values);
      }
      if (Array.isArray(first)) {
        return sumDecimalValues(first);
      }
      const single = parseDecimalParts(first);
      if (!single) {
        return 0;
      }
      return sumDecimalValues([first]);
    }
    return sumDecimalValues(args);
  });

  jsonLogic.add_operation('count', function (this: unknown, arg: unknown) {
    if (Array.isArray(arg)) {
      return arg.length;
    }
    if (typeof arg !== 'string' || arg.length === 0) {
      return 0;
    }
    const detailCode = arg.startsWith('details.') ? arg.slice('details.'.length) : arg;
    if (detailCode.length === 0 || detailCode.includes('.')) {
      return 0;
    }
    return resolveDetailRows(this, detailCode).length;
  });

  jsonLogic.add_operation('today', () => currentTodayProvider());
}

// 模块加载时注册自定义运算符
registerCustomOperations();

function insertNestedParamValue(
  root: Record<string, unknown>,
  dottedKey: string,
  value: unknown,
): void {
  const segments = dottedKey.split('.').filter(Boolean);
  if (segments.length <= 1) {
    return;
  }

  let current = root;
  for (let i = 0; i < segments.length - 1; i++) {
    const seg = segments[i];
    if (isPlainRecord(current[seg])) {
      current = current[seg] as Record<string, unknown>;
    } else if (!Object.prototype.hasOwnProperty.call(current, seg)) {
      const nextObj: Record<string, unknown> = {};
      current[seg] = nextObj;
      current = nextObj;
    } else {
      // 避免覆盖已存在的标量键
      return;
    }
  }

  const leafKey = segments[segments.length - 1];
  if (!Object.prototype.hasOwnProperty.call(current, leafKey)) {
    current[leafKey] = value;
  }
}

function buildParamObject(rawParam?: Record<string, unknown>): Record<string, unknown> {
  const paramObj: Record<string, unknown> = {};
  if (!rawParam) {
    return paramObj;
  }

  for (const [rawKey, val] of Object.entries(rawParam)) {
    const key = rawKey.trim();
    if (key.length === 0) {
      continue;
    }
    paramObj[key] = isPlainRecord(val) ? { ...val } : val;
    if (key.includes('.')) {
      insertNestedParamValue(paramObj, key, val);
    }
  }

  return paramObj;
}

function normalizeEvalData(data: RuleDataRecord): RuleDataRecord {
  if (!isPlainRecord(data)) {
    return {};
  }

  const copy: RuleDataRecord = { ...data };

  if (isPlainRecord(copy.header)) {
    if (!Object.prototype.hasOwnProperty.call(copy, 'head')) {
      copy.head = copy.header;
    }
    for (const [key, val] of Object.entries(copy.header)) {
      if (!Object.prototype.hasOwnProperty.call(copy, key)) {
        copy[key] = val;
      }
    }
  } else if (isPlainRecord(copy.head)) {
    if (!Object.prototype.hasOwnProperty.call(copy, 'header')) {
      copy.header = copy.head;
    }
    for (const [key, val] of Object.entries(copy.head)) {
      if (!Object.prototype.hasOwnProperty.call(copy, key)) {
        copy[key] = val;
      }
    }
  }

  if (isPlainRecord(copy.details)) {
    for (const [key, val] of Object.entries(copy.details)) {
      if (!Object.prototype.hasOwnProperty.call(copy, key)) {
        copy[key] = val;
      }
    }
  }

  if (isPlainRecord(copy.param)) {
    copy.param = buildParamObject(copy.param);
  }

  if (!Object.prototype.hasOwnProperty.call(copy, 'today')) {
    copy.today = currentTodayProvider();
  }

  return copy;
}

/**
 * 构造 JSON Logic 求值上下文数据：
 * 同时支持扁平访问与作用域访问（head / header / line / details / ref / param / user / today）
 */
export function buildEvalData(
  header: RuleDataRecord = {},
  details: RuleDetailsMap = {},
  row?: RuleDataRecord,
  options?: RuleEvalContextOptions,
): RuleDataRecord {
  const root: RuleDataRecord = {};

  for (const [key, val] of Object.entries(details)) {
    if (!RESERVED_CONTEXT_ROOTS.has(key)) {
      root[key] = val;
    }
  }

  for (const [key, val] of Object.entries(header)) {
    if (!RESERVED_CONTEXT_ROOTS.has(key)) {
      root[key] = val;
    }
  }

  if (row) {
    for (const [key, val] of Object.entries(row)) {
      if (!RESERVED_CONTEXT_ROOTS.has(key)) {
        root[key] = val;
      }
    }
    root.line = row;
  }

  root.header = header;
  root.head = header;
  root.details = details;
  root.ref = options?.ref ?? {};
  root.param = buildParamObject(options?.param);
  root.user = options?.user ?? {};
  root.today = options?.today ?? currentTodayProvider();

  return root;
}

function unwrapVarStringPath(node: unknown): string | null {
  if (!isPlainRecord(node) || !Object.prototype.hasOwnProperty.call(node, 'var')) {
    return null;
  }
  const varArg = node.var;
  if (typeof varArg === 'string' && varArg.length > 0) {
    return varArg;
  }
  if (Array.isArray(varArg) && typeof varArg[0] === 'string' && varArg[0].length > 0) {
    return varArg[0];
  }
  return null;
}

/**
 * 规范化表达式：将 { sum: [{ var: 'details.items.amount' }] } 转为 { sum: ['details.items.amount'] }，
 * 使路径引用写法与 { sum: 'items.amount' } 在求值时保持完全一致
 */
function normalizeLogicForEval(node: unknown): unknown {
  if (Array.isArray(node)) {
    return node.map(normalizeLogicForEval);
  }
  if (!isPlainRecord(node)) {
    return node;
  }

  const keys = Object.keys(node);
  if (keys.length === 1) {
    const op = keys[0];
    const rawVal = node[op];
    if (op === 'sum' || op === 'count') {
      const arg = Array.isArray(rawVal) ? (rawVal.length === 1 ? rawVal[0] : undefined) : rawVal;
      const varPath = unwrapVarStringPath(arg);
      if (varPath !== null && (op === 'count' || varPath.includes('.'))) {
        return { [op]: [varPath] };
      }
    }
  }

  const next: Record<string, unknown> = {};
  for (const key of keys) {
    next[key] = normalizeLogicForEval(node[key]);
  }
  return next;
}

/**
 * 执行 JSON Logic 表达式求值
 */
export function evaluateJsonLogic(
  logic: JsonLogic | undefined | null,
  data: RuleDataRecord = {},
): unknown {
  if (logic === undefined || logic === null) {
    return null;
  }
  const normalized = normalizeLogicForEval(logic);
  const normalizedData = normalizeEvalData(data);
  return jsonLogic.apply(
    normalized as jsonLogic.RulesLogic<jsonLogic.AdditionalOperation>,
    normalizedData,
  );
}

/**
 * 对条件表达式求布尔值（用于 readonlyWhen、hiddenWhen、visibleWhen、enabledWhen）
 * 空表达式、null、undefined、空对象 {} 统一返回 false
 */
export function evaluateCondition(
  logic: JsonLogic | undefined | null,
  data: RuleDataRecord = {},
): boolean {
  if (logic === undefined || logic === null || logic === '') {
    return false;
  }
  if (isPlainRecord(logic) && Object.keys(logic).length === 0) {
    return false;
  }
  return jsonLogic.truthy(evaluateJsonLogic(logic, data));
}

function collectTypedRefs(node: unknown, out: LogicVarRef[]): void {
  if (node === null || node === undefined || typeof node !== 'object') {
    return;
  }
  if (Array.isArray(node)) {
    for (const item of node) {
      collectTypedRefs(item, out);
    }
    return;
  }

  const record = node as Record<string, unknown>;
  if (Object.prototype.hasOwnProperty.call(record, 'var')) {
    const varVal = record.var;
    if (typeof varVal === 'string') {
      if (varVal.length > 0) {
        out.push({ ref: varVal, kind: 'var' });
      }
    } else if (Array.isArray(varVal)) {
      if (typeof varVal[0] === 'string' && varVal[0].length > 0) {
        out.push({ ref: varVal[0], kind: 'var' });
      }
      for (let i = 1; i < varVal.length; i++) {
        collectTypedRefs(varVal[i], out);
      }
    }
    return;
  }

  if (Object.prototype.hasOwnProperty.call(record, 'sum')) {
    const sumArg = record.sum;
    const args = Array.isArray(sumArg) ? sumArg : [sumArg];
    for (const item of args) {
      if (typeof item === 'string' && item.length > 0) {
        out.push({ ref: item, kind: 'sum' });
      } else {
        const innerVar = unwrapVarStringPath(item);
        if (innerVar !== null) {
          out.push({ ref: innerVar, kind: 'sum' });
        } else {
          collectTypedRefs(item, out);
        }
      }
    }
    return;
  }

  if (Object.prototype.hasOwnProperty.call(record, 'count')) {
    const countArg = record.count;
    const args = Array.isArray(countArg) ? countArg : [countArg];
    for (const item of args) {
      if (typeof item === 'string' && item.length > 0) {
        out.push({ ref: item, kind: 'count' });
      } else {
        const innerVar = unwrapVarStringPath(item);
        if (innerVar !== null) {
          out.push({ ref: innerVar, kind: 'count' });
        } else {
          collectTypedRefs(item, out);
        }
      }
    }
    return;
  }

  for (const value of Object.values(record)) {
    collectTypedRefs(value, out);
  }
}

/**
 * 提取表达式中所有变量引用及其来源运算符（供配置校验器使用）
 */
export function extractTypedVarRefsFromLogic(logic: unknown): LogicVarRef[] {
  const refs: LogicVarRef[] = [];
  collectTypedRefs(logic, refs);
  return refs;
}

/**
 * 提取 JSON Logic 表达式中的全部变量路径引用（覆盖 var、sum、count），按首次出现顺序去重
 */
export function extractVarRefsFromLogic(logic: unknown): string[] {
  const seen = new Set<string>();
  const result: string[] = [];
  for (const item of extractTypedVarRefsFromLogic(logic)) {
    if (!seen.has(item.ref)) {
      seen.add(item.ref);
      result.push(item.ref);
    }
  }
  return result;
}

function getComputeTargetKey(rule: Rule): string | null {
  if (rule.type !== 'compute' || typeof rule.target !== 'string' || rule.target.length === 0) {
    return null;
  }
  if (!rule.scope || rule.scope === 'header') {
    return `header.${rule.target}`;
  }
  if (typeof rule.scope === 'object' && typeof rule.scope.detail === 'string') {
    return `details.${rule.scope.detail}.${rule.target}`;
  }
  return null;
}

function resolveDependencyNodeKey(
  item: LogicVarRef,
  ruleScope: RuleScope,
): string | null {
  const { ref, kind } = item;
  const parts = ref.split('.').filter(Boolean);
  if (parts.length === 0) {
    return null;
  }

  const root = parts[0];
  if (root === 'header' || root === 'head') {
    return parts.length === 2 ? `header.${parts[1]}` : null;
  }

  if (root === 'line') {
    if (
      parts.length === 2 &&
      ruleScope &&
      typeof ruleScope === 'object' &&
      typeof ruleScope.detail === 'string'
    ) {
      return `details.${ruleScope.detail}.${parts[1]}`;
    }
    return null;
  }

  if (root === 'ref' || root === 'param' || root === 'user' || (root === 'today' && parts.length === 1)) {
    return null;
  }

  if (root === 'details') {
    return parts.length === 3 ? `details.${parts[1]}.${parts[2]}` : null;
  }

  if (parts.length === 2) {
    return `details.${parts[0]}.${parts[1]}`;
  }

  if (kind === 'count') {
    return null;
  }

  if (parts.length === 1) {
    if (!ruleScope || ruleScope === 'header') {
      return `header.${parts[0]}`;
    }
    if (typeof ruleScope === 'object' && typeof ruleScope.detail === 'string') {
      return `details.${ruleScope.detail}.${parts[0]}`;
    }
  }

  return null;
}

/**
 * 检测计算规则之间的循环依赖（支持主表内部、明细表内部以及跨表汇总循环）
 * 返回所有检出的依赖环节点路径数组；无环时返回空数组 []
 */
export function detectRuleCycles(rules: Rule[]): string[][] {
  const adjacency = new Map<string, Set<string>>();
  const targetNodes = new Set<string>();

  for (const rule of rules) {
    const targetKey = getComputeTargetKey(rule);
    if (!targetKey) {
      continue;
    }
    targetNodes.add(targetKey);
    if (!adjacency.has(targetKey)) {
      adjacency.set(targetKey, new Set());
    }
    const deps = adjacency.get(targetKey)!;
    for (const refItem of extractTypedVarRefsFromLogic(rule.logic)) {
      const depKey = resolveDependencyNodeKey(refItem, rule.scope);
      if (depKey) {
        deps.add(depKey);
      }
    }
  }

  // 只保留指向计算规则目标节点的边，聚焦计算规则之间的依赖环
  for (const [, deps] of adjacency) {
    for (const dep of Array.from(deps)) {
      if (!targetNodes.has(dep)) {
        deps.delete(dep);
      }
    }
  }

  const state = new Map<string, 0 | 1 | 2>();
  const stack: string[] = [];
  const cycles: string[][] = [];
  const seenSignatures = new Set<string>();

  function dfs(node: string): void {
    state.set(node, 1);
    stack.push(node);

    const deps = adjacency.get(node);
    if (deps) {
      for (const dep of deps) {
        const depState = state.get(dep) ?? 0;
        if (depState === 1) {
          const startIdx = stack.indexOf(dep);
          const cycle = [...stack.slice(startIdx), dep];
          const signature = cycle.slice(0, -1).sort().join('|');
          if (!seenSignatures.has(signature)) {
            seenSignatures.add(signature);
            cycles.push(cycle);
          }
        } else if (depState === 0) {
          dfs(dep);
        }
      }
    }

    stack.pop();
    state.set(node, 2);
  }

  for (const node of targetNodes) {
    if ((state.get(node) ?? 0) === 0) {
      dfs(node);
    }
  }

  return cycles;
}

function sortComputeRulesTopologically(computeRules: Rule[]): Rule[] {
  const count = computeRules.length;
  const targetToIndices = new Map<string, number[]>();

  computeRules.forEach((rule, idx) => {
    const key = getComputeTargetKey(rule);
    if (!key) {
      return;
    }
    const list = targetToIndices.get(key) ?? [];
    list.push(idx);
    targetToIndices.set(key, list);
  });

  // 边方向：前置计算规则 idx -> 依赖它的后续计算规则 nextIdx
  const dependents = Array.from({ length: count }, () => new Set<number>());
  const inDegree = new Array<number>(count).fill(0);

  computeRules.forEach((rule, idx) => {
    for (const refItem of extractTypedVarRefsFromLogic(rule.logic)) {
      const depKey = resolveDependencyNodeKey(refItem, rule.scope);
      if (!depKey) {
        continue;
      }
      const producerIndices = targetToIndices.get(depKey);
      if (!producerIndices) {
        continue;
      }
      for (const pIdx of producerIndices) {
        if (pIdx !== idx && !dependents[pIdx].has(idx)) {
          dependents[pIdx].add(idx);
          inDegree[idx] += 1;
        }
      }
    }
  });

  const queue: number[] = [];
  for (let i = 0; i < count; i++) {
    if (inDegree[i] === 0) {
      queue.push(i);
    }
  }

  const ordered: Rule[] = [];
  while (queue.length > 0) {
    // 保持原有规则下标较小的优先执行，确保确定性
    queue.sort((a, b) => a - b);
    const current = queue.shift()!;
    ordered.push(computeRules[current]);

    for (const nextIdx of dependents[current]) {
      inDegree[nextIdx] -= 1;
      if (inDegree[nextIdx] === 0) {
        queue.push(nextIdx);
      }
    }
  }

  return ordered;
}

function findTargetField(config: PageConfig, rule: Rule): Field | undefined {
  if (!rule.target) {
    return undefined;
  }
  if (rule.scope === 'header') {
    return config.header?.fields?.find((f) => f.code === rule.target);
  }
  if (rule.scope && typeof rule.scope === 'object' && typeof rule.scope.detail === 'string') {
    const detailCode = rule.scope.detail;
    const detail = config.details?.find((d) => d.code === detailCode);
    return detail?.fields?.find((f) => f.code === rule.target);
  }
  return undefined;
}

function roundByTargetField(value: unknown, targetField: Field | undefined): unknown {
  if (typeof value !== 'number') {
    return value;
  }
  if (targetField?.dataType === 'int') {
    return roundHalfAwayFromZero(value, 0);
  }
  if (targetField?.dataType === 'decimal') {
    return roundHalfAwayFromZero(value, targetField.scale ?? 2);
  }
  return Number.isFinite(value) ? value : 0;
}

/**
 * 按依赖拓扑顺序执行计算规则（纯函数、不可变更新）
 * 数值结果按目标字段 scale 自动四舍五入（decimal 默认 2 位，int 默认 0 位）
 */
export function applyComputeRules(
  config: PageConfig,
  header: RuleDataRecord,
  details: RuleDetailsMap = {},
  contextOptions?: RuleEvalContextOptions,
): { header: RuleDataRecord; details: RuleDetailsMap } {
  const computeRules = (config.rules ?? []).filter(
    (rule) => rule.type === 'compute' && getComputeTargetKey(rule) !== null,
  );

  const cycles = detectRuleCycles(computeRules);
  if (cycles.length > 0) {
    const cycleDesc = cycles.map((c) => c.join(' -> ')).join('；');
    throw new Error(`计算规则存在循环依赖，无法执行计算：${cycleDesc}`);
  }

  const nextHeader: RuleDataRecord = { ...header };
  const nextDetails: RuleDetailsMap = {};

  for (const [detailCode, rows] of Object.entries(details)) {
    nextDetails[detailCode] = Array.isArray(rows) ? rows.map((row) => ({ ...row })) : [];
  }
  for (const detail of config.details ?? []) {
    if (!Object.prototype.hasOwnProperty.call(nextDetails, detail.code)) {
      nextDetails[detail.code] = [];
    }
  }

  const orderedRules = sortComputeRulesTopologically(computeRules);
  for (const rule of orderedRules) {
    const target = rule.target!;
    const targetField = findTargetField(config, rule);

    if (!rule.scope || rule.scope === 'header') {
      const evalData = buildEvalData(nextHeader, nextDetails, undefined, contextOptions);
      const raw = evaluateJsonLogic(rule.logic, evalData);
      nextHeader[target] = roundByTargetField(raw, targetField);
    } else if (
      typeof rule.scope === 'object' &&
      typeof rule.scope.detail === 'string'
    ) {
      const detailCode = rule.scope.detail;
      const rows = nextDetails[detailCode] ?? [];
      rows.forEach((row, rowIndex) => {
        const rowContext =
          contextOptions?.resolveDetailRowContext?.(detailCode, row, rowIndex) ??
          contextOptions;
        const evalData = buildEvalData(nextHeader, nextDetails, row, rowContext);
        const raw = evaluateJsonLogic(rule.logic, evalData);
        row[target] = roundByTargetField(raw, targetField);
      });
    }
  }

  return {
    header: nextHeader,
    details: nextDetails,
  };
}

function isRuleActiveInStage(rule: Rule, stage: RuleStage): boolean {
  const stages = Array.isArray(rule.stages) && rule.stages.length > 0 ? rule.stages : ['save'];
  return stages.includes(stage);
}

/**
 * 执行校验规则（JSON Logic 返回真值视为通过，假值触发违规提示）
 * 支持按 stage 过滤（stages 缺省视为 ['save']）与 trigger 过滤，并返回 level 与 field 定位
 */
export function evaluateValidateRules(
  config: PageConfig,
  header: RuleDataRecord,
  details: RuleDetailsMap = {},
  triggerOrOptions?: RuleTrigger | EvaluateValidateOptions,
): ValidateRuleViolation[] {
  const options: EvaluateValidateOptions =
    typeof triggerOrOptions === 'string'
      ? { trigger: triggerOrOptions }
      : (triggerOrOptions ?? {});
  const { trigger, stage = 'save', context } = options;

  const violations: ValidateRuleViolation[] = [];
  const rules = config.rules ?? [];

  for (const rule of rules) {
    if (rule.type !== 'validate') {
      continue;
    }
    if (!isRuleActiveInStage(rule, stage)) {
      continue;
    }

    const effectiveTrigger: RuleTrigger = rule.trigger ?? 'save';
    if (trigger !== undefined && effectiveTrigger !== trigger) {
      continue;
    }

    const message =
      typeof rule.message === 'string' && rule.message.trim().length > 0
        ? rule.message
        : '规则校验未通过';
    const level: RuleLevel = rule.level === 'warn' ? 'warn' : 'error';
    const field =
      typeof rule.field === 'string' && rule.field.trim().length > 0
        ? rule.field.trim()
        : typeof rule.target === 'string' && rule.target.trim().length > 0
          ? rule.target.trim()
          : undefined;

    if (!rule.scope || rule.scope === 'header') {
      const evalData = buildEvalData(header, details, undefined, context);
      if (!jsonLogic.truthy(evaluateJsonLogic(rule.logic, evalData))) {
        violations.push({
          ruleId: rule.id,
          scope: rule.scope ?? 'header',
          message,
          trigger: effectiveTrigger,
          level,
          ...(field !== undefined ? { field } : {}),
        });
      }
    } else if (
      typeof rule.scope === 'object' &&
      typeof rule.scope.detail === 'string'
    ) {
      const detailCode = rule.scope.detail;
      const rows = Array.isArray(details[detailCode]) ? details[detailCode] : [];
      rows.forEach((row, rowIndex) => {
        const rowContext =
          context?.resolveDetailRowContext?.(detailCode, row, rowIndex) ??
          context;
        const evalData = buildEvalData(header, details, row, rowContext);
        if (!jsonLogic.truthy(evaluateJsonLogic(rule.logic, evalData))) {
          violations.push({
            ruleId: rule.id,
            scope: rule.scope,
            rowIndex,
            message,
            trigger: effectiveTrigger,
            level,
            ...(field !== undefined ? { field } : {}),
          });
        }
      });
    }
  }

  return violations;
}

function collectAllConfigVarReferences(config: PageConfig): Set<string> {
  const refs = new Set<string>();
  const collect = (logic: unknown) => {
    if (logic === undefined || logic === null) {
      return;
    }
    for (const ref of extractVarRefsFromLogic(logic)) {
      refs.add(ref);
    }
  };

  for (const field of config.header?.fields ?? []) {
    collect(field.form?.readonlyWhen);
    collect(field.form?.hiddenWhen);
  }
  for (const detail of config.details ?? []) {
    for (const field of detail.fields ?? []) {
      collect(field.form?.readonlyWhen);
      collect(field.form?.hiddenWhen);
    }
  }
  for (const rule of config.rules ?? []) {
    collect(rule.logic);
  }

  return refs;
}

/**
 * 提取页面配置所有规则与条件表达式中引用的 ref.{fieldCode}.* 字段编码集合
 */
export function extractReferencedFields(config: PageConfig): Set<string> {
  const fields = new Set<string>();
  for (const varRef of collectAllConfigVarReferences(config)) {
    if (!varRef.startsWith('ref.')) {
      continue;
    }
    const rest = varRef.slice('ref.'.length);
    const dotIdx = rest.indexOf('.');
    const fieldCode = (dotIdx > 0 ? rest.slice(0, dotIdx) : rest).trim();
    if (fieldCode) {
      fields.add(fieldCode);
    }
  }
  return fields;
}

/**
 * 提取页面配置所有规则与条件表达式中引用的 param.{key} 参数键集合
 */
export function extractReferencedParamKeys(config: PageConfig): Set<string> {
  const keys = new Set<string>();
  for (const varRef of collectAllConfigVarReferences(config)) {
    if (!varRef.startsWith('param.')) {
      continue;
    }
    const key = varRef.slice('param.'.length).trim();
    if (key) {
      keys.add(key);
    }
  }
  return keys;
}
