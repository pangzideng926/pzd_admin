import { useMemo, useState } from 'react';
import { Code2, Sparkles, Wand2 } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import type {
  DetailTable,
  Field,
  JsonLogic,
  RuleScope,
  StatusField,
} from '@/shared/lowcode';

export interface JsonLogicEditorProps {
  idPrefix: string;
  mode: 'compute' | 'condition';
  value?: JsonLogic;
  scope?: RuleScope;
  headerFields: readonly Field[];
  details: readonly DetailTable[];
  statusFields?: readonly StatusField[];
  extraRefOptions?: readonly FieldRefOption[];
  extraParamOptions?: readonly FieldRefOption[];
  onChange: (next: JsonLogic | undefined) => void;
  allowClear?: boolean;
}

type ArithmeticOp = '+' | '-' | '*' | '/';
type CompareOp = '==' | '!=' | '>' | '>=' | '<' | '<=';

export interface FieldRefOption {
  label: string;
  value: string;
}

function isPlainObject(v: unknown): v is Record<string, unknown> {
  return v !== null && typeof v === 'object' && !Array.isArray(v);
}

function buildFieldRefOptions(
  scope: RuleScope | undefined,
  headerFields: readonly Field[],
  details: readonly DetailTable[],
  statusFields: readonly StatusField[] = [],
): FieldRefOption[] {
  const options: FieldRefOption[] = [];
  const isDetailScope = scope && typeof scope === 'object' && typeof scope.detail === 'string';

  if (isDetailScope) {
    const detail = details.find((d) => d.code === scope.detail);
    for (const f of detail?.fields ?? []) {
      options.push({
        label: `当前明细 · ${f.label || f.code} (line.${f.code})`,
        value: `line.${f.code}`,
      });
    }
    for (const f of headerFields) {
      options.push({
        label: `单头 · ${f.label || f.code} (head.${f.code})`,
        value: `head.${f.code}`,
      });
    }
  } else {
    for (const f of headerFields) {
      options.push({
        label: `单头 · ${f.label || f.code} (head.${f.code})`,
        value: `head.${f.code}`,
      });
    }
  }

  for (const sf of statusFields) {
    options.push({
      label: `状态 · ${sf.label || sf.code} (head.${sf.code})`,
      value: `head.${sf.code}`,
    });
  }

  options.push(
    { label: '系统 · 单据状态 (head.doc_status)', value: 'head.doc_status' },
    { label: '用户 · 用户ID (user.id)', value: 'user.id' },
    { label: '用户 · 账号 (user.account)', value: 'user.account' },
    { label: '用户 · 机构ID (user.orgId)', value: 'user.orgId' },
    { label: '日期 · 今天 (today)', value: 'today' },
  );
  return options;
}

function extractVarPath(node: unknown): string | null {
  if (!isPlainObject(node) || !Object.prototype.hasOwnProperty.call(node, 'var')) {
    return null;
  }
  const arg = node.var;
  if (typeof arg === 'string') return arg;
  if (Array.isArray(arg) && typeof arg[0] === 'string') return arg[0];
  return null;
}

function parseArithmeticNode(node: unknown): {
  op: ArithmeticOp;
  leftType: 'var' | 'const';
  leftVal: string;
  rightType: 'var' | 'const';
  rightVal: string;
  useRound: boolean;
  roundDigits: number;
} | null {
  let inner = node;
  let useRound = false;
  let roundDigits = 2;

  if (isPlainObject(node) && Array.isArray(node.round) && node.round.length >= 1) {
    useRound = true;
    roundDigits = typeof node.round[1] === 'number' ? node.round[1] : 2;
    inner = node.round[0];
  }

  if (!isPlainObject(inner)) {
    return null;
  }

  const ops: ArithmeticOp[] = ['+', '-', '*', '/'];
  const matchedOp = ops.find((op) => Array.isArray(inner[op]) && (inner[op] as unknown[]).length === 2);
  if (!matchedOp) {
    return null;
  }

  const [left, right] = inner[matchedOp] as [unknown, unknown];
  const leftVar = extractVarPath(left);
  const rightVar = extractVarPath(right);

  const isSimpleConst = (val: unknown) =>
    typeof val === 'number' || typeof val === 'string' || typeof val === 'boolean';

  if (leftVar === null && !isSimpleConst(left)) return null;
  if (rightVar === null && !isSimpleConst(right)) return null;

  return {
    op: matchedOp,
    leftType: leftVar !== null ? 'var' : 'const',
    leftVal: leftVar !== null ? leftVar : String(left),
    rightType: rightVar !== null ? 'var' : 'const',
    rightVal: rightVar !== null ? rightVar : String(right),
    useRound,
    roundDigits,
  };
}

function parseConditionNode(node: unknown): {
  op: CompareOp;
  leftType: 'var' | 'today';
  leftVar: string;
  rightType: 'const' | 'var' | 'today' | 'null';
  rightVal: string;
} | null {
  if (!isPlainObject(node)) return null;
  const ops: CompareOp[] = ['==', '!=', '>', '>=', '<', '<='];
  const matchedOp = ops.find((op) => Array.isArray(node[op]) && (node[op] as unknown[]).length === 2);
  if (!matchedOp) return null;

  const [left, right] = node[matchedOp] as [unknown, unknown];
  const leftIsToday = isPlainObject(left) && Object.prototype.hasOwnProperty.call(left, 'today');
  const leftVar = extractVarPath(left);
  if (!leftIsToday && leftVar === null) return null;

  const rightIsToday = isPlainObject(right) && Object.prototype.hasOwnProperty.call(right, 'today');
  const rightVar = extractVarPath(right);
  let rightType: 'const' | 'var' | 'today' | 'null' = 'const';
  let rightVal = '';
  if (right === null) {
    rightType = 'null';
  } else if (rightIsToday) {
    rightType = 'today';
  } else if (rightVar !== null) {
    rightType = 'var';
    rightVal = rightVar;
  } else if (typeof right === 'number' || typeof right === 'string' || typeof right === 'boolean') {
    rightType = 'const';
    rightVal = String(right);
  } else {
    return null;
  }

  return {
    op: matchedOp,
    leftType: leftIsToday ? 'today' : 'var',
    leftVar: leftVar ?? '',
    rightType,
    rightVal,
  };
}

function parseConstScalar(raw: string): string | number | boolean {
  const trimmed = raw.trim();
  if (trimmed === 'true') return true;
  if (trimmed === 'false') return false;
  if (trimmed !== '' && !Number.isNaN(Number(trimmed))) {
    return Number(trimmed);
  }
  return raw;
}

/**
 * 可视化与 JSON 双模规则表达式编辑器（支持计算公式与条件表达式）
 */
export function JsonLogicEditor({
  idPrefix,
  mode,
  value,
  scope = 'header',
  headerFields,
  details,
  statusFields = [],
  extraRefOptions = [],
  extraParamOptions = [],
  onChange,
  allowClear = false,
}: JsonLogicEditorProps) {
  const [editorMode, setEditorMode] = useState<'visual' | 'json'>('visual');
  const [rawText, setRawText] = useState(() =>
    value !== undefined && value !== null ? JSON.stringify(value, null, 2) : '',
  );
  const [jsonError, setJsonError] = useState<string | null>(null);
  const [helperTarget, setHelperTarget] = useState<'left' | 'right'>('left');
  const [paramKeyInput, setParamKeyInput] = useState('');

  const fieldOptions = useMemo(() => {
    const base = buildFieldRefOptions(scope, headerFields, details, statusFields);
    const seen = new Set(base.map((o) => o.value));
    const merged = [...base];
    for (const opt of [...extraRefOptions, ...extraParamOptions]) {
      if (!seen.has(opt.value)) {
        seen.add(opt.value);
        merged.push(opt);
      }
    }
    return merged;
  }, [scope, headerFields, details, statusFields, extraRefOptions, extraParamOptions]);

  const isDetailScope = Boolean(
    scope && typeof scope === 'object' && typeof scope.detail === 'string',
  );
  const scopedDetail = isDetailScope
    ? details.find((d) => d.code === (scope as { detail: string }).detail)
    : undefined;
  const sourceCapableFields = useMemo(() => {
    const list = isDetailScope
      ? [...(scopedDetail?.fields ?? []), ...headerFields]
      : [...headerFields];
    return list.filter((f) => Boolean(f.source));
  }, [isDetailScope, scopedDetail, headerFields]);

  // 汇总/计数可选明细表及明细字段
  const firstDetail = details[0];
  const parsedSum = useMemo(() => {
    if (!isPlainObject(value) || !Object.prototype.hasOwnProperty.call(value, 'sum')) {
      return null;
    }
    const arg = Array.isArray(value.sum) ? value.sum[0] : value.sum;
    const path = typeof arg === 'string' ? arg : extractVarPath(arg);
    if (!path) return null;
    const normalized = path.startsWith('details.') ? path.slice('details.'.length) : path;
    const [detailCode, fieldCode] = normalized.split('.');
    if (!detailCode || !fieldCode) return null;
    return { detailCode, fieldCode };
  }, [value]);

  const parsedCount = useMemo(() => {
    if (!isPlainObject(value) || !Object.prototype.hasOwnProperty.call(value, 'count')) {
      return null;
    }
    const arg = Array.isArray(value.count) ? value.count[0] : value.count;
    const path = typeof arg === 'string' ? arg : extractVarPath(arg);
    if (!path) return null;
    return path.startsWith('details.') ? path.slice('details.'.length) : path;
  }, [value]);

  const parsedArithmetic = useMemo(() => parseArithmeticNode(value), [value]);
  const parsedCondition = useMemo(() => parseConditionNode(value), [value]);

  const [computeKind, setComputeKind] = useState<'arithmetic' | 'sum' | 'count'>(() => {
    if (parsedSum) return 'sum';
    if (parsedCount) return 'count';
    return 'arithmetic';
  });

  const [arithState, setArithState] = useState(() => ({
    op: parsedArithmetic?.op ?? ('*' as ArithmeticOp),
    leftType: parsedArithmetic?.leftType ?? ('var' as 'var' | 'const'),
    leftVal: parsedArithmetic?.leftVal ?? (fieldOptions[0]?.value || 'qty'),
    rightType: parsedArithmetic?.rightType ?? ('var' as 'var' | 'const'),
    rightVal: parsedArithmetic?.rightVal ?? (fieldOptions[1]?.value || 'price'),
    useRound: parsedArithmetic?.useRound ?? false,
    roundDigits: parsedArithmetic?.roundDigits ?? 2,
  }));

  const [sumState, setSumState] = useState(() => ({
    detailCode: parsedSum?.detailCode ?? (firstDetail?.code || 'items'),
    fieldCode:
      parsedSum?.fieldCode ??
      (firstDetail?.fields.find((f) => f.dataType === 'decimal' || f.dataType === 'int')?.code ||
        firstDetail?.fields[0]?.code ||
        'amount'),
  }));

  const [countDetailCode, setCountDetailCode] = useState(
    () => parsedCount ?? (firstDetail?.code || 'items'),
  );

  const [condState, setCondState] = useState(() => ({
    op: parsedCondition?.op ?? ('>=' as CompareOp),
    leftType: parsedCondition?.leftType ?? ('var' as 'var' | 'today'),
    leftVar: parsedCondition?.leftVar ?? (fieldOptions[0]?.value || 'doc_status'),
    rightType: parsedCondition?.rightType ?? ('const' as 'const' | 'var' | 'today' | 'null'),
    rightVal: parsedCondition?.rightVal ?? '1',
  }));

  const applyNewLogic = (next: JsonLogic | undefined) => {
    setRawText(next !== undefined && next !== null ? JSON.stringify(next, null, 2) : '');
    setJsonError(null);
    onChange(next);
  };

  const emitArithmetic = (nextState: typeof arithState) => {
    setArithState(nextState);
    const leftNode =
      nextState.leftType === 'var'
        ? { var: nextState.leftVal }
        : parseConstScalar(nextState.leftVal);
    const rightNode =
      nextState.rightType === 'var'
        ? { var: nextState.rightVal }
        : parseConstScalar(nextState.rightVal);
    const expr: JsonLogic = { [nextState.op]: [leftNode, rightNode] };
    applyNewLogic(nextState.useRound ? { round: [expr, nextState.roundDigits] } : expr);
  };

  const emitSum = (nextSum: typeof sumState) => {
    setSumState(nextSum);
    applyNewLogic({ sum: `${nextSum.detailCode}.${nextSum.fieldCode}` });
  };

  const emitCount = (detailCode: string) => {
    setCountDetailCode(detailCode);
    applyNewLogic({ count: detailCode });
  };

  const emitCondition = (nextCond: typeof condState) => {
    setCondState(nextCond);
    const leftNode =
      nextCond.leftType === 'today' ? { today: [] } : { var: nextCond.leftVar };
    let rightNode: unknown;
    if (nextCond.rightType === 'null') {
      rightNode = null;
    } else if (nextCond.rightType === 'today') {
      rightNode = { today: [] };
    } else if (nextCond.rightType === 'var') {
      rightNode = { var: nextCond.rightVal };
    } else {
      rightNode = parseConstScalar(nextCond.rightVal);
    }
    applyNewLogic({ [nextCond.op]: [leftNode, rightNode] });
  };

  const handleApplyPreset = (presetLogic: JsonLogic) => {
    applyNewLogic(presetLogic);
    if (mode === 'compute') {
      if (isPlainObject(presetLogic) && Object.prototype.hasOwnProperty.call(presetLogic, 'sum')) {
        setComputeKind('sum');
        const path = String(presetLogic.sum);
        const [d, f] = path.split('.');
        if (d && f) setSumState({ detailCode: d, fieldCode: f });
      } else if (isPlainObject(presetLogic) && Object.prototype.hasOwnProperty.call(presetLogic, 'count')) {
        setComputeKind('count');
        setCountDetailCode(String(presetLogic.count));
      } else {
        const parsed = parseArithmeticNode(presetLogic);
        if (parsed) {
          setComputeKind('arithmetic');
          setArithState(parsed);
        }
      }
    } else {
      const parsed = parseConditionNode(presetLogic);
      if (parsed) {
        setCondState(parsed);
      }
    }
  };

  const handleModeSwitch = (nextMode: 'visual' | 'json') => {
    if (nextMode === 'json') {
      setRawText(value !== undefined && value !== null ? JSON.stringify(value, null, 2) : '');
      setJsonError(null);
    }
    setEditorMode(nextMode);
  };

  const handleRawChange = (nextText: string) => {
    setRawText(nextText);
    const trimmed = nextText.trim();
    if (!trimmed) {
      setJsonError(null);
      if (allowClear) {
        onChange(undefined);
      }
      return;
    }
    try {
      const parsed = JSON.parse(trimmed) as JsonLogic;
      setJsonError(null);
      onChange(parsed);
    } catch {
      // 输入过程中暂不报错，失焦时提示语法错误
    }
  };

  const handleRawBlur = () => {
    const trimmed = rawText.trim();
    if (!trimmed) {
      setJsonError(null);
      if (allowClear) {
        onChange(undefined);
      }
      return;
    }
    try {
      const parsed = JSON.parse(trimmed) as JsonLogic;
      setJsonError(null);
      onChange(parsed);
    } catch {
      setJsonError('JSON 格式无效，请检查括号与引号');
    }
  };

  const handleInsertVariable = (varPath: string) => {
    const trimmed = varPath.trim();
    if (!trimmed) return;

    if (editorMode === 'json') {
      const snippet = JSON.stringify({ var: trimmed });
      const nextRaw = rawText.trim() ? `${rawText.trim()} ${snippet}` : snippet;
      setRawText(nextRaw);
      try {
        const parsed = JSON.parse(nextRaw) as JsonLogic;
        setJsonError(null);
        onChange(parsed);
      } catch {
        // 多表达式拼接过程中可能暂时非合法完整 JSON
      }
      return;
    }

    if (mode === 'compute') {
      if (computeKind !== 'arithmetic') {
        setComputeKind('arithmetic');
      }
      if (helperTarget === 'left') {
        emitArithmetic({ ...arithState, leftType: 'var', leftVal: trimmed });
      } else {
        emitArithmetic({ ...arithState, rightType: 'var', rightVal: trimmed });
      }
      return;
    }

    if (helperTarget === 'left') {
      emitCondition({ ...condState, leftType: 'var', leftVar: trimmed });
    } else {
      emitCondition({ ...condState, rightType: 'var', rightVal: trimmed });
    }
  };

  const selectedSumDetail = details.find((d) => d.code === sumState.detailCode) ?? firstDetail;
  const sumFieldOptions = (selectedSumDetail?.fields ?? []).map((f) => ({
    label: `${f.label || f.code} (${f.code})`,
    value: f.code,
  }));

  return (
    <div className="space-y-2.5 rounded-lg border border-border bg-muted/20 p-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-1.5">
          <Wand2 className="h-3.5 w-3.5 text-primary" />
          <span className="text-xs font-medium text-foreground">
            {mode === 'compute' ? '计算公式表达式' : '条件判断表达式'}
          </span>
          {value !== undefined && value !== null ? (
            <Badge variant="outline" className="font-mono text-[10px]">
              JSON Logic
            </Badge>
          ) : null}
        </div>
        <div className="flex items-center gap-2">
          {allowClear && value !== undefined ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="h-6 px-2 text-xs text-muted-foreground"
              onClick={() => applyNewLogic(undefined)}
            >
              清空
            </Button>
          ) : null}
          <Segmented<'visual' | 'json'>
            size="sm"
            value={editorMode}
            onChange={handleModeSwitch}
            options={[
              {
                label: (
                  <span className="inline-flex items-center gap-1">
                    <Sparkles className="h-3 w-3" />
                    可视化
                  </span>
                ),
                value: 'visual',
              },
              {
                label: (
                  <span className="inline-flex items-center gap-1">
                    <Code2 className="h-3 w-3" />
                    JSON源码
                  </span>
                ),
                value: 'json',
              },
            ]}
          />
        </div>
      </div>

      {editorMode === 'visual' ? (
        <div className="space-y-2.5">
          {/* 常用模板预设 */}
          <div className="flex flex-wrap items-center gap-1.5">
            <span className="text-[11px] text-muted-foreground">常用模板：</span>
            {mode === 'compute' ? (
              <>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-6 px-2 text-[11px]"
                  onClick={() =>
                    handleApplyPreset({ '*': [{ var: 'qty' }, { var: 'price' }] })
                  }
                >
                  qty × price
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-6 px-2 text-[11px]"
                  onClick={() =>
                    handleApplyPreset({
                      round: [{ '*': [{ var: 'qty' }, { var: 'price' }] }, 2],
                    })
                  }
                >
                  round(x, 2)
                </Button>
                {details.length > 0 ? (
                  <>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="h-6 px-2 text-[11px]"
                      onClick={() =>
                        handleApplyPreset({
                          sum: `${sumState.detailCode}.${sumState.fieldCode}`,
                        })
                      }
                    >
                      sum(明细字段)
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="h-6 px-2 text-[11px]"
                      onClick={() =>
                        handleApplyPreset({ count: countDetailCode })
                      }
                    >
                      count(明细行)
                    </Button>
                  </>
                ) : null}
              </>
            ) : (
              <>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-6 px-2 text-[11px]"
                  onClick={() =>
                    handleApplyPreset({
                      '>=': [{ var: 'delivery_date' }, { var: 'order_date' }],
                    })
                  }
                >
                  交货日期 ≥ 订单日期
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-6 px-2 text-[11px]"
                  onClick={() =>
                    handleApplyPreset({ '>=': [{ var: 'doc_status' }, 1] })
                  }
                >
                  doc_status ≥ 1
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-6 px-2 text-[11px]"
                  onClick={() =>
                    handleApplyPreset({
                      '>=': [{ var: 'delivery_date' }, { today: [] }],
                    })
                  }
                >
                  日期 ≥ 今天
                </Button>
                {details.length > 0 ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-6 px-2 text-[11px]"
                    onClick={() =>
                      applyNewLogic({ '>': [{ count: firstDetail?.code ?? 'items' }, 0] })
                    }
                  >
                    明细不少于 1 行
                  </Button>
                ) : null}
              </>
            )}
          </div>

          {mode === 'compute' ? (
            <div className="space-y-2">
              <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
                <div className="space-y-1">
                  <Label htmlFor={`${idPrefix}-compute-kind`} className="text-[11px]">
                    公式类型
                  </Label>
                  <SimpleSelect
                    id={`${idPrefix}-compute-kind`}
                    aria-label="公式类型"
                    className="h-8 text-xs"
                    value={computeKind}
                    onValueChange={(val) => {
                      const nextKind = val as 'arithmetic' | 'sum' | 'count';
                      setComputeKind(nextKind);
                      if (nextKind === 'sum') emitSum(sumState);
                      else if (nextKind === 'count') emitCount(countDetailCode);
                      else emitArithmetic(arithState);
                    }}
                    options={[
                      { label: '四则运算 (+ - × ÷)', value: 'arithmetic' },
                      { label: '明细列求和 (sum)', value: 'sum', disabled: details.length === 0 },
                      { label: '明细行数 (count)', value: 'count', disabled: details.length === 0 },
                    ]}
                  />
                </div>
              </div>

              {computeKind === 'arithmetic' ? (
                <div className="space-y-2 rounded-md border border-border/70 bg-background p-2.5">
                  <div className="grid grid-cols-1 gap-2 sm:grid-cols-5">
                    <div className="space-y-1 sm:col-span-2">
                      <Label className="text-[11px]">左操作数</Label>
                      <div className="flex gap-1">
                        <SimpleSelect
                          aria-label="左操作数类型"
                          className="h-8 w-20 shrink-0 text-xs"
                          value={arithState.leftType}
                          onValueChange={(val) =>
                            emitArithmetic({
                              ...arithState,
                              leftType: val as 'var' | 'const',
                            })
                          }
                          options={[
                            { label: '字段', value: 'var' },
                            { label: '常量', value: 'const' },
                          ]}
                        />
                        {arithState.leftType === 'var' ? (
                          <SimpleSelect
                            aria-label="左操作数字段"
                            className="h-8 flex-1 text-xs"
                            value={arithState.leftVal}
                            onValueChange={(val) =>
                              emitArithmetic({ ...arithState, leftVal: val })
                            }
                            options={
                              fieldOptions.some((o) => o.value === arithState.leftVal)
                                ? fieldOptions
                                : [
                                    { label: arithState.leftVal, value: arithState.leftVal },
                                    ...fieldOptions,
                                  ]
                            }
                          />
                        ) : (
                          <Input
                            aria-label="左操作数常量"
                            className="h-8 flex-1 text-xs"
                            value={arithState.leftVal}
                            onChange={(e) =>
                              emitArithmetic({ ...arithState, leftVal: e.target.value })
                            }
                          />
                        )}
                      </div>
                    </div>

                    <div className="space-y-1">
                      <Label className="text-[11px]">运算符</Label>
                      <SimpleSelect
                        aria-label="算术运算符"
                        className="h-8 text-xs"
                        value={arithState.op}
                        onValueChange={(val) =>
                          emitArithmetic({ ...arithState, op: val as ArithmeticOp })
                        }
                        options={[
                          { label: '加 (+)', value: '+' },
                          { label: '减 (-)', value: '-' },
                          { label: '乘 (*)', value: '*' },
                          { label: '除 (/)', value: '/' },
                        ]}
                      />
                    </div>

                    <div className="space-y-1 sm:col-span-2">
                      <Label className="text-[11px]">右操作数</Label>
                      <div className="flex gap-1">
                        <SimpleSelect
                          aria-label="右操作数类型"
                          className="h-8 w-20 shrink-0 text-xs"
                          value={arithState.rightType}
                          onValueChange={(val) =>
                            emitArithmetic({
                              ...arithState,
                              rightType: val as 'var' | 'const',
                            })
                          }
                          options={[
                            { label: '字段', value: 'var' },
                            { label: '常量', value: 'const' },
                          ]}
                        />
                        {arithState.rightType === 'var' ? (
                          <SimpleSelect
                            aria-label="右操作数字段"
                            className="h-8 flex-1 text-xs"
                            value={arithState.rightVal}
                            onValueChange={(val) =>
                              emitArithmetic({ ...arithState, rightVal: val })
                            }
                            options={
                              fieldOptions.some((o) => o.value === arithState.rightVal)
                                ? fieldOptions
                                : [
                                    { label: arithState.rightVal, value: arithState.rightVal },
                                    ...fieldOptions,
                                  ]
                            }
                          />
                        ) : (
                          <Input
                            aria-label="右操作数常量"
                            className="h-8 flex-1 text-xs"
                            value={arithState.rightVal}
                            onChange={(e) =>
                              emitArithmetic({ ...arithState, rightVal: e.target.value })
                            }
                          />
                        )}
                      </div>
                    </div>
                  </div>

                  <div className="flex flex-wrap items-center gap-3 pt-1">
                    <label className="flex items-center gap-2 text-xs">
                      <Switch
                        checked={arithState.useRound}
                        onCheckedChange={(useRound) =>
                          emitArithmetic({ ...arithState, useRound })
                        }
                      />
                      <span>套用 round 四舍五入</span>
                    </label>
                    {arithState.useRound ? (
                      <div className="flex items-center gap-1.5">
                        <span className="text-xs text-muted-foreground">小数位</span>
                        <Input
                          aria-label="舍入小数位"
                          type="number"
                          min={0}
                          max={6}
                          className="h-7 w-16 text-xs"
                          value={arithState.roundDigits}
                          onChange={(e) =>
                            emitArithmetic({
                              ...arithState,
                              roundDigits: Math.max(0, Number(e.target.value) || 0),
                            })
                          }
                        />
                      </div>
                    ) : null}
                  </div>
                </div>
              ) : null}

              {computeKind === 'sum' ? (
                <div className="grid grid-cols-1 gap-2 rounded-md border border-border/70 bg-background p-2.5 sm:grid-cols-2">
                  <div className="space-y-1">
                    <Label className="text-[11px]">明细表</Label>
                    <SimpleSelect
                      aria-label="求和明细表"
                      className="h-8 text-xs"
                      value={sumState.detailCode}
                      onValueChange={(detailCode) => {
                        const targetDetail = details.find((d) => d.code === detailCode);
                        const firstField = targetDetail?.fields[0]?.code ?? 'amount';
                        emitSum({ detailCode, fieldCode: firstField });
                      }}
                      options={details.map((d) => ({
                        label: `${d.title} (${d.code})`,
                        value: d.code,
                      }))}
                    />
                  </div>
                  <div className="space-y-1">
                    <Label className="text-[11px]">汇总列字段</Label>
                    <SimpleSelect
                      aria-label="求和字段"
                      className="h-8 text-xs"
                      value={sumState.fieldCode}
                      onValueChange={(fieldCode) =>
                        emitSum({ ...sumState, fieldCode })
                      }
                      options={
                        sumFieldOptions.some((o) => o.value === sumState.fieldCode)
                          ? sumFieldOptions
                          : [
                              { label: sumState.fieldCode, value: sumState.fieldCode },
                              ...sumFieldOptions,
                            ]
                      }
                    />
                  </div>
                </div>
              ) : null}

              {computeKind === 'count' ? (
                <div className="rounded-md border border-border/70 bg-background p-2.5">
                  <div className="space-y-1">
                    <Label className="text-[11px]">统计行数的明细表</Label>
                    <SimpleSelect
                      aria-label="计数明细表"
                      className="h-8 text-xs"
                      value={countDetailCode}
                      onValueChange={(val) => emitCount(val)}
                      options={details.map((d) => ({
                        label: `${d.title} (${d.code})`,
                        value: d.code,
                      }))}
                    />
                  </div>
                </div>
              ) : null}
            </div>
          ) : (
            <div className="grid grid-cols-1 gap-2 rounded-md border border-border/70 bg-background p-2.5 sm:grid-cols-5">
              <div className="space-y-1 sm:col-span-2">
                <Label className="text-[11px]">左值字段</Label>
                <div className="flex gap-1">
                  <SimpleSelect
                    aria-label="条件左值类型"
                    className="h-8 w-20 shrink-0 text-xs"
                    value={condState.leftType}
                    onValueChange={(val) =>
                      emitCondition({ ...condState, leftType: val as 'var' | 'today' })
                    }
                    options={[
                      { label: '字段', value: 'var' },
                      { label: 'today()', value: 'today' },
                    ]}
                  />
                  {condState.leftType === 'var' ? (
                    <SimpleSelect
                      aria-label="条件左字段"
                      className="h-8 flex-1 text-xs"
                      value={condState.leftVar}
                      onValueChange={(val) =>
                        emitCondition({ ...condState, leftVar: val })
                      }
                      options={
                        fieldOptions.some((o) => o.value === condState.leftVar)
                          ? fieldOptions
                          : [
                              { label: condState.leftVar, value: condState.leftVar },
                              ...fieldOptions,
                            ]
                      }
                    />
                  ) : (
                    <div className="flex h-8 flex-1 items-center rounded-md border border-input bg-muted/40 px-2 font-mono text-xs text-muted-foreground">
                      today()
                    </div>
                  )}
                </div>
              </div>

              <div className="space-y-1">
                <Label className="text-[11px]">比较符</Label>
                <SimpleSelect
                  aria-label="比较运算符"
                  className="h-8 text-xs"
                  value={condState.op}
                  onValueChange={(val) =>
                    emitCondition({ ...condState, op: val as CompareOp })
                  }
                  options={[
                    { label: '等于 (==)', value: '==' },
                    { label: '不等于 (!=)', value: '!=' },
                    { label: '大于 (>)', value: '>' },
                    { label: '大于等于 (>=)', value: '>=' },
                    { label: '小于 (<)', value: '<' },
                    { label: '小于等于 (<=)', value: '<=' },
                  ]}
                />
              </div>

              <div className="space-y-1 sm:col-span-2">
                <Label className="text-[11px]">右值对比</Label>
                <div className="flex gap-1">
                  <SimpleSelect
                    aria-label="条件右值类型"
                    className="h-8 w-20 shrink-0 text-xs"
                    value={condState.rightType}
                    onValueChange={(val) =>
                      emitCondition({
                        ...condState,
                        rightType: val as 'const' | 'var' | 'today' | 'null',
                      })
                    }
                    options={[
                      { label: '常量', value: 'const' },
                      { label: '字段', value: 'var' },
                      { label: 'today()', value: 'today' },
                      { label: '空值 null', value: 'null' },
                    ]}
                  />
                  {condState.rightType === 'const' ? (
                    <Input
                      aria-label="条件右常量"
                      className="h-8 flex-1 text-xs"
                      value={condState.rightVal}
                      placeholder="输入数值或文本"
                      onChange={(e) =>
                        emitCondition({ ...condState, rightVal: e.target.value })
                      }
                    />
                  ) : condState.rightType === 'var' ? (
                    <SimpleSelect
                      aria-label="条件右字段"
                      className="h-8 flex-1 text-xs"
                      value={condState.rightVal || fieldOptions[0]?.value || ''}
                      onValueChange={(val) =>
                        emitCondition({ ...condState, rightVal: val })
                      }
                      options={
                        fieldOptions.some((o) => o.value === condState.rightVal)
                          ? fieldOptions
                          : [
                              { label: condState.rightVal || '选择字段', value: condState.rightVal },
                              ...fieldOptions,
                            ]
                      }
                    />
                  ) : (
                    <div className="flex h-8 flex-1 items-center rounded-md border border-input bg-muted/40 px-2 font-mono text-xs text-muted-foreground">
                      {condState.rightType === 'today' ? 'today()' : 'null'}
                    </div>
                  )}
                </div>
              </div>
            </div>
          )}

          {value !== undefined && value !== null ? (
            <div className="rounded bg-background/80 px-2.5 py-1.5 font-mono text-[11px] text-muted-foreground">
              当前表达式：{JSON.stringify(value)}
            </div>
          ) : null}
        </div>
      ) : (
        <div className="space-y-1.5">
          <Textarea
            id={`${idPrefix}-raw-json`}
            aria-label="规则 JSON 源码"
            rows={4}
            className="font-mono text-xs"
            value={rawText}
            placeholder='例如：{"*": [{"var": "qty"}, {"var": "price"}]}'
            onChange={(e) => handleRawChange(e.target.value)}
            onBlur={handleRawBlur}
          />
          {jsonError ? <p className="text-xs text-destructive">{jsonError}</p> : null}
        </div>
      )}

      {/* 变量助手：支持 head.* / line.* / ref.* / param.* / user.* / today */}
      <div className="space-y-2 rounded-md border border-border/70 bg-background/70 p-2.5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <span className="text-[11px] font-medium text-foreground">
            变量助手（点击填入{editorMode === 'json' ? '源码' : helperTarget === 'left' ? '左值' : '右值'}）
          </span>
          {editorMode === 'visual' ? (
            <div className="flex items-center gap-1">
              <Button
                type="button"
                size="sm"
                variant={helperTarget === 'left' ? 'default' : 'outline'}
                className="h-5 px-2 text-[10px]"
                onClick={() => setHelperTarget('left')}
              >
                填入左值
              </Button>
              <Button
                type="button"
                size="sm"
                variant={helperTarget === 'right' ? 'default' : 'outline'}
                className="h-5 px-2 text-[10px]"
                onClick={() => setHelperTarget('right')}
              >
                填入右值
              </Button>
            </div>
          ) : null}
        </div>

        <div className="flex flex-wrap gap-1">
          {headerFields.slice(0, 6).map((f) => (
            <Button
              key={`head-${f.code}`}
              type="button"
              size="sm"
              variant="outline"
              className="h-6 px-1.5 font-mono text-[10px]"
              onClick={() => handleInsertVariable(`head.${f.code}`)}
            >
              head.{f.code}
            </Button>
          ))}
          {isDetailScope &&
            (scopedDetail?.fields ?? []).slice(0, 6).map((f) => (
              <Button
                key={`line-${f.code}`}
                type="button"
                size="sm"
                variant="outline"
                className="h-6 px-1.5 font-mono text-[10px]"
                onClick={() => handleInsertVariable(`line.${f.code}`)}
              >
                line.{f.code}
              </Button>
            ))}
          {sourceCapableFields.slice(0, 4).map((f) => (
            <Button
              key={`ref-${f.code}`}
              type="button"
              size="sm"
              variant="outline"
              className="h-6 px-1.5 font-mono text-[10px]"
              onClick={() => handleInsertVariable(`ref.${f.code}.code`)}
            >
              ref.{f.code}.*
            </Button>
          ))}
          <Button
            type="button"
            size="sm"
            variant="outline"
            className="h-6 px-1.5 font-mono text-[10px]"
            onClick={() => handleInsertVariable('user.id')}
          >
            user.id
          </Button>
          <Button
            type="button"
            size="sm"
            variant="outline"
            className="h-6 px-1.5 font-mono text-[10px]"
            onClick={() => handleInsertVariable('user.orgId')}
          >
            user.orgId
          </Button>
          <Button
            type="button"
            size="sm"
            variant="outline"
            className="h-6 px-1.5 font-mono text-[10px]"
            onClick={() => handleInsertVariable('today')}
          >
            today
          </Button>
        </div>

        {extraRefOptions.length > 0 ? (
          <div className="flex items-center gap-1.5">
            <SimpleSelect
              aria-label="选择引用字段 ref.*"
              value=""
              placeholder="选择关联引用字段 ref.* 插入..."
              onValueChange={(val) => {
                if (val) {
                  handleInsertVariable(val);
                }
              }}
              className="h-7 flex-1 text-[11px]"
              options={extraRefOptions.map((o) => ({
                label: o.label,
                value: o.value,
              }))}
            />
          </div>
        ) : null}

        <div className="flex flex-wrap items-center gap-1.5">
          {extraParamOptions.length > 0 ? (
            <SimpleSelect
              aria-label="选择系统参数 param.*"
              value=""
              placeholder="选择参数 param.*..."
              onValueChange={(val) => {
                if (val) {
                  handleInsertVariable(val);
                }
              }}
              className="h-7 min-w-44 flex-1 text-[11px]"
              options={extraParamOptions.map((o) => ({
                label: o.label,
                value: o.value,
              }))}
            />
          ) : null}
          <Input
            aria-label="参数键变量输入"
            value={paramKeyInput}
            placeholder="输入 param.* 参数键（如 po.max_discount）"
            className="h-7 flex-1 font-mono text-[11px]"
            onChange={(e) => setParamKeyInput(e.target.value)}
          />
          <Button
            type="button"
            size="sm"
            variant="outline"
            className="h-7 px-2 text-[11px]"
            disabled={!paramKeyInput.trim()}
            onClick={() => {
              const raw = paramKeyInput.trim();
              const path = raw.startsWith('param.') ? raw : `param.${raw}`;
              handleInsertVariable(path);
              setParamKeyInput('');
            }}
          >
            插入 param.*
          </Button>
        </div>
      </div>
    </div>
  );
}
