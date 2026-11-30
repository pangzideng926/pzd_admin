/* eslint-disable react-refresh/only-export-components -- Formily connect/observer/Object.assign component adapters */
import * as React from 'react';
import { isField, type ArrayField, type GeneralField } from '@formily/core';
import {
  connect,
  mapProps,
  observer,
  RecursionField,
  Schema,
  useField,
  useFieldSchema,
} from '@formily/react';
import { Plus, Trash2 } from 'lucide-react';
import { Button } from '@/components/ui/button';
import {
  Card as ShadcnCard,
  CardContent,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import { Checkbox as ShadcnCheckbox } from '@/components/ui/checkbox';
import { Input as ShadcnInput } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import {
  Select as ShadcnSelect,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/components/ui/select';
import { Switch as ShadcnSwitch } from '@/components/ui/switch';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Textarea as ShadcnTextarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';

export interface OptionItem {
  label: React.ReactNode;
  value: string | number | boolean;
  disabled?: boolean;
}

interface FormLayoutContextValue {
  labelWidth?: number;
}

const FormLayoutContext = React.createContext<FormLayoutContextValue>({});

interface FormGridContextValue {
  maxColumns: number;
}

const FormGridContext = React.createContext<FormGridContextValue>({ maxColumns: 2 });

interface FormItemContextValue {
  controlId: string;
  labelId: string;
  hasError: boolean;
}

const FormItemContext = React.createContext<FormItemContextValue | null>(null);

export interface FormLayoutProps {
  labelWidth?: number;
  className?: string;
  children?: React.ReactNode;
}

export const FormLayout: React.FC<FormLayoutProps> = ({
  labelWidth,
  className,
  children,
}) => {
  const value = React.useMemo(() => ({ labelWidth }), [labelWidth]);
  return (
    <FormLayoutContext.Provider value={value}>
      <div className={cn('space-y-4', className)}>{children}</div>
    </FormLayoutContext.Provider>
  );
};

export interface FormGridProps {
  maxColumns?: number;
  minColumns?: number;
  columnGap?: number;
  rowGap?: number;
  labelWidth?: number;
  className?: string;
  style?: React.CSSProperties;
  children?: React.ReactNode;
}

export interface GridColumnProps {
  gridSpan?: number;
  className?: string;
  style?: React.CSSProperties;
  children?: React.ReactNode;
}

const GridColumn: React.FC<GridColumnProps> = ({
  gridSpan = 1,
  className,
  style,
  children,
}) => {
  const { maxColumns } = React.useContext(FormGridContext);
  const clampedSpan = Math.max(1, Math.min(gridSpan, maxColumns || gridSpan));
  return (
    <div
      className={cn('min-w-0', className)}
      style={{
        gridColumn: clampedSpan > 1 ? `span ${clampedSpan} / span ${clampedSpan}` : undefined,
        ...style,
      }}
    >
      {children}
    </div>
  );
};

type FormGridComponent = React.FC<FormGridProps> & {
  GridColumn: React.FC<GridColumnProps>;
};

export const FormGrid: FormGridComponent = Object.assign(
  (({
    maxColumns = 2,
    columnGap,
    rowGap,
    className,
    style,
    children,
  }: FormGridProps) => {
    const cols = Math.max(1, maxColumns);
    const contextVal = React.useMemo(() => ({ maxColumns: cols }), [cols]);
    return (
      <FormGridContext.Provider value={contextVal}>
        <div
          className={cn('grid items-start gap-4', className)}
          style={{
            gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))`,
            ...(columnGap !== undefined ? { columnGap } : {}),
            ...(rowGap !== undefined ? { rowGap } : {}),
            ...style,
          }}
        >
          {children}
        </div>
      </FormGridContext.Provider>
    );
  }) as React.FC<FormGridProps>,
  {
    GridColumn,
  },
);

export interface FormCardProps {
  title?: React.ReactNode;
  size?: 'default' | 'small';
  className?: string;
  style?: React.CSSProperties;
  children?: React.ReactNode;
}

export const Card: React.FC<FormCardProps> = ({
  title,
  className,
  style,
  children,
}) => (
  <ShadcnCard className={cn('mb-4 shadow-xs', className)} style={style}>
    {title ? (
      <CardHeader className="border-b border-border/70 px-4 py-3">
        <CardTitle className="text-sm font-semibold">{title}</CardTitle>
      </CardHeader>
    ) : null}
    <CardContent className="p-4">{children}</CardContent>
  </ShadcnCard>
);

export interface FormItemProps {
  label?: React.ReactNode;
  required?: boolean;
  gridSpan?: number;
  className?: string;
  style?: React.CSSProperties;
  children?: React.ReactNode;
}

export const FormItem: React.FC<FormItemProps> = observer(
  ({ label, required, gridSpan, className, style, children }) => {
    const field = useField();
    const { maxColumns } = React.useContext(FormGridContext);
    const reactId = React.useId();

    if (field && field.display === 'none') {
      return null;
    }

    const displayLabel = label ?? field?.title;
    const isRequired = Boolean(required ?? (isField(field) ? field.required : false));
    const errors = isField(field) ? field.selfErrors : [];
    const errorText = errors.length > 0 ? String(errors[0]) : '';
    const clampedSpan =
      gridSpan && gridSpan > 1
        ? Math.max(1, Math.min(gridSpan, maxColumns || gridSpan))
        : undefined;

    const controlId = `lc-field-${reactId}`;
    const labelId = `lc-label-${reactId}`;

    return (
      <FormItemContext.Provider
        value={{ controlId, labelId, hasError: Boolean(errorText) }}
      >
        <div
          className={cn('min-w-0 space-y-1.5', className)}
          style={{
            ...(clampedSpan
              ? { gridColumn: `span ${clampedSpan} / span ${clampedSpan}` }
              : {}),
            ...style,
          }}
        >
          {displayLabel ? (
            <Label
              id={labelId}
              htmlFor={controlId}
              className="text-xs font-medium text-foreground/90"
            >
              <span>{displayLabel}</span>
              {isRequired ? (
                <span className="text-destructive" aria-hidden="true">
                  *
                </span>
              ) : null}
            </Label>
          ) : null}
          <div>{children}</div>
          {errorText ? (
            <p role="alert" className="text-xs font-medium text-destructive">
              {errorText}
            </p>
          ) : null}
        </div>
      </FormItemContext.Provider>
    );
  },
);

const readOnlyInputClasses =
  'read-only:bg-muted/50 read-only:text-muted-foreground read-only:cursor-default';

interface BaseInputProps
  extends Omit<React.InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange'> {
  value?: string | number | null;
  onChange?: (value: string) => void;
}

const BaseInput: React.FC<BaseInputProps> = ({
  id,
  value,
  onChange,
  className,
  readOnly,
  disabled,
  ...rest
}) => {
  const ctx = React.useContext(FormItemContext);
  return (
    <ShadcnInput
      id={id ?? ctx?.controlId}
      value={value ?? ''}
      readOnly={readOnly}
      disabled={disabled}
      aria-invalid={ctx?.hasError || undefined}
      onChange={(e) => onChange?.(e.target.value)}
      className={cn(
        readOnlyInputClasses,
        ctx?.hasError && 'border-destructive focus-visible:ring-destructive/30',
        className,
      )}
      {...rest}
    />
  );
};

interface BaseTextAreaProps
  extends Omit<
    React.TextareaHTMLAttributes<HTMLTextAreaElement>,
    'value' | 'onChange'
  > {
  value?: string | null;
  onChange?: (value: string) => void;
}

const BaseTextArea: React.FC<BaseTextAreaProps> = ({
  id,
  value,
  onChange,
  className,
  readOnly,
  disabled,
  ...rest
}) => {
  const ctx = React.useContext(FormItemContext);
  return (
    <ShadcnTextarea
      id={id ?? ctx?.controlId}
      value={value ?? ''}
      readOnly={readOnly}
      disabled={disabled}
      aria-invalid={ctx?.hasError || undefined}
      onChange={(e) => onChange?.(e.target.value)}
      className={cn(
        readOnlyInputClasses,
        ctx?.hasError && 'border-destructive focus-visible:ring-destructive/30',
        className,
      )}
      {...rest}
    />
  );
};

function mapFieldPatternProps<
  T extends { disabled?: boolean; readOnly?: boolean },
>(props: T, field: GeneralField): T {
  if (!isField(field)) {
    return props;
  }
  return {
    ...props,
    disabled: Boolean(props.disabled) || field.disabled,
    readOnly: Boolean(props.readOnly) || field.readOnly,
  };
}

const ConnectedInput = connect(BaseInput, mapProps(mapFieldPatternProps));
const ConnectedTextArea = connect(BaseTextArea, mapProps(mapFieldPatternProps));

type InputComponent = typeof ConnectedInput & {
  TextArea: typeof ConnectedTextArea;
};

export const Input: InputComponent = Object.assign(ConnectedInput, {
  TextArea: ConnectedTextArea,
});

interface BaseNumberPickerProps
  extends Omit<
    React.InputHTMLAttributes<HTMLInputElement>,
    'value' | 'onChange' | 'type'
  > {
  value?: number | string | null;
  precision?: number;
  onChange?: (value: number | undefined) => void;
}

const BaseNumberPicker: React.FC<BaseNumberPickerProps> = ({
  id,
  value,
  precision,
  onChange,
  className,
  style,
  readOnly,
  disabled,
  ...rest
}) => {
  const ctx = React.useContext(FormItemContext);
  const step =
    precision === 0
      ? '1'
      : precision && precision > 0
        ? String(Math.pow(10, -precision))
        : 'any';

  return (
    <ShadcnInput
      id={id ?? ctx?.controlId}
      type="number"
      step={step}
      value={value === undefined || value === null ? '' : String(value)}
      readOnly={readOnly}
      disabled={disabled}
      aria-invalid={ctx?.hasError || undefined}
      style={style}
      onChange={(e) => {
        const raw = e.target.value;
        if (raw === '') {
          onChange?.(undefined);
          return;
        }
        const parsed = Number(raw);
        if (!Number.isNaN(parsed)) {
          onChange?.(parsed);
        }
      }}
      className={cn(
        'tabular-nums',
        readOnlyInputClasses,
        ctx?.hasError && 'border-destructive focus-visible:ring-destructive/30',
        className,
      )}
      {...rest}
    />
  );
};

export const NumberPicker = connect(
  BaseNumberPicker,
  mapProps(mapFieldPatternProps),
);

interface BaseDatePickerProps
  extends Omit<
    React.InputHTMLAttributes<HTMLInputElement>,
    'value' | 'onChange' | 'type'
  > {
  value?: string | null;
  showTime?: boolean;
  format?: string;
  onChange?: (value: string | undefined) => void;
}

function toDomDateValue(raw: string | null | undefined, showTime: boolean): string {
  if (!raw) return '';
  const trimmed = String(raw).trim();
  if (!trimmed) return '';
  if (!showTime) {
    return trimmed.slice(0, 10);
  }
  const normalized = trimmed.replace(' ', 'T');
  return normalized.length >= 16 ? normalized.slice(0, 19) : normalized;
}

function fromDomDateValue(raw: string, showTime: boolean): string | undefined {
  if (!raw) return undefined;
  if (!showTime) {
    return raw;
  }
  const withSpace = raw.replace('T', ' ');
  return withSpace.length === 16 ? `${withSpace}:00` : withSpace;
}

const BaseDatePicker: React.FC<BaseDatePickerProps> = ({
  id,
  value,
  showTime = false,
  format: _format,
  onChange,
  className,
  style,
  readOnly,
  disabled,
  ...rest
}) => {
  void _format;
  const ctx = React.useContext(FormItemContext);
  return (
    <ShadcnInput
      id={id ?? ctx?.controlId}
      type={showTime ? 'datetime-local' : 'date'}
      step={showTime ? 1 : undefined}
      value={toDomDateValue(value, showTime)}
      readOnly={readOnly}
      disabled={disabled}
      aria-invalid={ctx?.hasError || undefined}
      style={style}
      onChange={(e) => onChange?.(fromDomDateValue(e.target.value, showTime))}
      className={cn(
        readOnlyInputClasses,
        ctx?.hasError && 'border-destructive focus-visible:ring-destructive/30',
        className,
      )}
      {...rest}
    />
  );
};

export const DatePicker = connect(
  BaseDatePicker,
  mapProps(mapFieldPatternProps),
);

interface BaseSelectProps {
  id?: string;
  value?: string | number | boolean | null;
  options?: OptionItem[];
  placeholder?: string;
  allowClear?: boolean;
  disabled?: boolean;
  readOnly?: boolean;
  className?: string;
  style?: React.CSSProperties;
  'aria-label'?: string;
  onChange?: (value: string | number | boolean | undefined) => void;
}

const CLEAR_SELECT_SENTINEL = '__FORMILY_CLEAR_SELECT__';
const EMPTY_OPTION_SENTINEL = '__FORMILY_EMPTY_OPTION__';

const BaseSelect: React.FC<BaseSelectProps> = ({
  id,
  value,
  options = [],
  placeholder = '请选择',
  allowClear = true,
  disabled = false,
  readOnly = false,
  className,
  'aria-label': ariaLabel,
  onChange,
}) => {
  const ctx = React.useContext(FormItemContext);
  const valueByKey = React.useMemo(() => {
    const map = new Map<string, string | number | boolean>();
    for (const opt of options) {
      const strVal = String(opt.value);
      map.set(strVal === '' ? EMPTY_OPTION_SENTINEL : strVal, opt.value);
    }
    return map;
  }, [options]);

  const controlledValue =
    value === undefined || value === null
      ? ''
      : String(value) === ''
        ? EMPTY_OPTION_SENTINEL
        : String(value);

  return (
    <ShadcnSelect
      value={controlledValue}
      disabled={disabled || readOnly}
      onValueChange={(nextKey) => {
        if (nextKey === CLEAR_SELECT_SENTINEL) {
          onChange?.(undefined);
          return;
        }
        onChange?.(valueByKey.has(nextKey) ? valueByKey.get(nextKey) : nextKey);
      }}
    >
      <SelectTrigger
        id={id ?? ctx?.controlId}
        aria-label={ariaLabel}
        className={cn(
          'w-full',
          readOnly && 'bg-muted/50 text-muted-foreground',
          ctx?.hasError && 'border-destructive focus:ring-destructive/30',
          className,
        )}
      >
        <SelectValue placeholder={placeholder} />
      </SelectTrigger>
      <SelectContent>
        {allowClear && controlledValue !== '' ? (
          <SelectItem value={CLEAR_SELECT_SENTINEL} className="text-muted-foreground">
            清空选择
          </SelectItem>
        ) : null}
        {options.map((opt) => {
          const rawStr = String(opt.value);
          const itemKey = rawStr === '' ? EMPTY_OPTION_SENTINEL : rawStr;
          return (
            <SelectItem key={itemKey} value={itemKey} disabled={opt.disabled}>
              {opt.label}
            </SelectItem>
          );
        })}
      </SelectContent>
    </ShadcnSelect>
  );
};

export const Select = connect(
  BaseSelect,
  mapProps(
    {
      dataSource: 'options',
    },
    mapFieldPatternProps,
  ),
);

interface BaseRadioGroupProps {
  value?: string | number | boolean | null;
  options?: OptionItem[];
  disabled?: boolean;
  readOnly?: boolean;
  className?: string;
  onChange?: (value: string | number | boolean) => void;
}

const BaseRadioGroup: React.FC<BaseRadioGroupProps> = ({
  value,
  options = [],
  disabled = false,
  readOnly = false,
  className,
  onChange,
}) => {
  const ctx = React.useContext(FormItemContext);
  const valueByKey = React.useMemo(() => {
    const map = new Map<string, string | number | boolean>();
    for (const opt of options) {
      map.set(String(opt.value), opt.value);
    }
    return map;
  }, [options]);

  const isLocked = disabled || readOnly;

  return (
    <RadioGroup
      aria-labelledby={ctx?.labelId}
      value={value === undefined || value === null ? '' : String(value)}
      disabled={isLocked}
      onValueChange={(nextStr) => {
        if (isLocked) return;
        onChange?.(valueByKey.has(nextStr) ? valueByKey.get(nextStr)! : nextStr);
      }}
      className={cn('flex flex-wrap items-center gap-4 pt-1', className)}
    >
      {options.map((opt) => {
        const key = String(opt.value);
        return (
          <label
            key={key}
            className={cn(
              'inline-flex cursor-pointer items-center gap-2 text-sm text-foreground',
              (isLocked || opt.disabled) && 'cursor-not-allowed opacity-60',
            )}
          >
            <RadioGroupItem value={key} disabled={isLocked || opt.disabled} />
            <span>{opt.label}</span>
          </label>
        );
      })}
    </RadioGroup>
  );
};

const ConnectedRadioGroup = connect(
  BaseRadioGroup,
  mapProps(
    {
      dataSource: 'options',
    },
    mapFieldPatternProps,
  ),
);

const BaseRadio: React.FC<{
  checked?: boolean;
  disabled?: boolean;
  readOnly?: boolean;
  children?: React.ReactNode;
}> = ({ children }) => <>{children}</>;

type RadioComponent = typeof BaseRadio & {
  Group: typeof ConnectedRadioGroup;
};

export const Radio: RadioComponent = Object.assign(BaseRadio, {
  Group: ConnectedRadioGroup,
});

interface BaseCheckboxProps {
  id?: string;
  checked?: boolean;
  value?: boolean;
  disabled?: boolean;
  readOnly?: boolean;
  children?: React.ReactNode;
  className?: string;
  onChange?: (checked: boolean) => void;
}

const BaseCheckbox: React.FC<BaseCheckboxProps> = ({
  id,
  checked,
  value,
  disabled = false,
  readOnly = false,
  children,
  className,
  onChange,
}) => {
  const ctx = React.useContext(FormItemContext);
  const isLocked = disabled || readOnly;
  const isChecked = Boolean(checked ?? value);

  return (
    <label
      className={cn(
        'inline-flex cursor-pointer items-center gap-2 pt-1 text-sm text-foreground',
        isLocked && 'cursor-not-allowed opacity-60',
        className,
      )}
    >
      <ShadcnCheckbox
        id={id ?? ctx?.controlId}
        checked={isChecked}
        disabled={isLocked}
        onCheckedChange={(next) => {
          if (!isLocked) {
            onChange?.(next === true);
          }
        }}
      />
      {children ? <span>{children}</span> : null}
    </label>
  );
};

interface BaseCheckboxGroupProps {
  value?: Array<string | number | boolean> | null;
  options?: OptionItem[];
  disabled?: boolean;
  readOnly?: boolean;
  className?: string;
  onChange?: (values: Array<string | number | boolean>) => void;
}

const BaseCheckboxGroup: React.FC<BaseCheckboxGroupProps> = ({
  value,
  options = [],
  disabled = false,
  readOnly = false,
  className,
  onChange,
}) => {
  const ctx = React.useContext(FormItemContext);
  const isLocked = disabled || readOnly;
  const currentList = React.useMemo(
    () => (Array.isArray(value) ? value : []),
    [value],
  );
  const selectedKeys = React.useMemo(
    () => new Set(currentList.map((v) => String(v))),
    [currentList],
  );

  const toggleOption = (opt: OptionItem, checked: boolean) => {
    if (isLocked || opt.disabled) return;
    const key = String(opt.value);
    const next = currentList.filter((item) => String(item) !== key);
    if (checked) {
      next.push(opt.value);
    }
    onChange?.(next);
  };

  return (
    <div
      role="group"
      aria-labelledby={ctx?.labelId}
      className={cn('flex flex-wrap items-center gap-4 pt-1', className)}
    >
      {options.map((opt) => {
        const key = String(opt.value);
        const itemDisabled = isLocked || opt.disabled;
        return (
          <label
            key={key}
            className={cn(
              'inline-flex cursor-pointer items-center gap-2 text-sm text-foreground',
              itemDisabled && 'cursor-not-allowed opacity-60',
            )}
          >
            <ShadcnCheckbox
              checked={selectedKeys.has(key)}
              disabled={itemDisabled}
              onCheckedChange={(next) => toggleOption(opt, next === true)}
            />
            <span>{opt.label}</span>
          </label>
        );
      })}
    </div>
  );
};

const ConnectedCheckbox = connect(
  BaseCheckbox,
  mapProps(
    {
      value: 'checked',
    },
    mapFieldPatternProps,
  ),
);

const ConnectedCheckboxGroup = connect(
  BaseCheckboxGroup,
  mapProps(
    {
      dataSource: 'options',
    },
    mapFieldPatternProps,
  ),
);

type CheckboxComponent = typeof ConnectedCheckbox & {
  Group: typeof ConnectedCheckboxGroup;
};

export const Checkbox: CheckboxComponent = Object.assign(ConnectedCheckbox, {
  Group: ConnectedCheckboxGroup,
});

interface BaseSwitchProps {
  id?: string;
  checked?: boolean;
  value?: boolean;
  disabled?: boolean;
  readOnly?: boolean;
  className?: string;
  onChange?: (checked: boolean) => void;
}

const BaseSwitch: React.FC<BaseSwitchProps> = ({
  id,
  checked,
  value,
  disabled = false,
  readOnly = false,
  className,
  onChange,
}) => {
  const ctx = React.useContext(FormItemContext);
  const isLocked = disabled || readOnly;
  return (
    <div className="pt-1">
      <ShadcnSwitch
        id={id ?? ctx?.controlId}
        checked={Boolean(checked ?? value)}
        disabled={isLocked}
        className={className}
        onCheckedChange={(next) => {
          if (!isLocked) {
            onChange?.(next);
          }
        }}
      />
    </div>
  );
};

export const Switch = connect(
  BaseSwitch,
  mapProps(
    {
      value: 'checked',
    },
    mapFieldPatternProps,
  ),
);

// ── ArrayTable (Master-Detail Sub-Table) ──────────────────────────────────

interface ArrayTableContextValue {
  field: ArrayField;
}

interface ArrayTableRowContextValue {
  index: number;
}

const ArrayTableContext = React.createContext<ArrayTableContextValue | null>(null);
const ArrayTableRowContext = React.createContext<ArrayTableRowContextValue | null>(null);

interface ParsedColumnSource {
  key: string;
  schema: Schema;
  title?: React.ReactNode;
  width?: number | string;
  align?: 'left' | 'center' | 'right';
}

function collectColumnSources(itemsSchema: Schema | Schema[] | undefined): ParsedColumnSource[] {
  if (!itemsSchema) return [];
  const list = Array.isArray(itemsSchema) ? itemsSchema : [itemsSchema];
  const columns: ParsedColumnSource[] = [];

  for (const item of list) {
    for (const { key, schema } of Schema.getOrderProperties(item)) {
      const comp = String(schema['x-component'] ?? '');
      if (!comp.includes('Column')) continue;
      if (schema['x-display'] === 'none') continue;
      const compProps = (schema['x-component-props'] ?? {}) as Record<string, unknown>;
      columns.push({
        key: String(key),
        schema,
        title: (compProps.title as React.ReactNode) ?? schema.title,
        width: compProps.width as number | string | undefined,
        align: compProps.align as 'left' | 'center' | 'right' | undefined,
      });
    }
  }

  return columns;
}

const ArrayTableColumn: React.FC<{ children?: React.ReactNode }> = ({ children }) => (
  <>{children}</>
);

const ArrayTableIndex: React.FC = () => {
  const rowCtx = React.useContext(ArrayTableRowContext);
  return (
    <span className="inline-flex h-6 min-w-6 items-center justify-center rounded bg-muted px-1.5 text-xs font-medium text-muted-foreground tabular-nums">
      {(rowCtx?.index ?? 0) + 1}
    </span>
  );
};

const ArrayTableAddition: React.FC<{ title?: React.ReactNode; children?: React.ReactNode }> =
  observer(({ title, children }) => {
    const tableCtx = React.useContext(ArrayTableContext);
    const selfField = useField();
    const arrayField = tableCtx?.field;

    if (!arrayField) return null;
    if (selfField?.display === 'none') return null;
    if (arrayField.pattern === 'readOnly' || arrayField.disabled) return null;

    const label = children ?? title ?? selfField?.title ?? '添加';

    return (
      <Button
        type="button"
        variant="outline"
        size="sm"
        className="mt-2 w-full border-dashed text-muted-foreground hover:border-primary/50 hover:text-primary"
        onClick={() => {
          void arrayField.push({});
        }}
      >
        <Plus className="h-3.5 w-3.5" />
        <span>{label}</span>
      </Button>
    );
  });

const ArrayTableRemove: React.FC<{ title?: string }> = observer(({ title }) => {
  const tableCtx = React.useContext(ArrayTableContext);
  const rowCtx = React.useContext(ArrayTableRowContext);
  const selfField = useField();
  const arrayField = tableCtx?.field;

  if (!arrayField || rowCtx === null) return null;
  if (selfField?.display === 'none') return null;
  if (arrayField.pattern === 'readOnly' || arrayField.disabled) return null;

  return (
    <Button
      type="button"
      variant="ghost"
      size="icon-sm"
      aria-label={title || `删除第 ${rowCtx.index + 1} 行`}
      className="h-7 w-7 text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
      onClick={() => {
        void arrayField.remove(rowCtx.index);
      }}
    >
      <Trash2 className="h-3.5 w-3.5" />
    </Button>
  );
});

const BaseArrayTable: React.FC<{ className?: string }> = observer(({ className }) => {
  const field = useField<ArrayField>();
  const schema = useFieldSchema();
  const dataSource = Array.isArray(field.value) ? field.value : [];

  const columns = React.useMemo(
    () => collectColumnSources(schema?.items),
    [schema],
  );

  const additions = React.useMemo(() => {
    if (!schema) return [];
    return Schema.getOrderProperties(schema).filter(({ schema: propSchema }) =>
      String(propSchema['x-component'] ?? '').includes('Addition'),
    );
  }, [schema]);

  const contextValue = React.useMemo(() => ({ field }), [field]);

  return (
    <ArrayTableContext.Provider value={contextValue}>
      <div className={cn('space-y-1', className)}>
        <div className="overflow-hidden rounded-lg border border-border bg-card">
          <Table>
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                {columns.map((col) => (
                  <TableHead
                    key={col.key}
                    style={{
                      width: col.width,
                      textAlign: col.align,
                    }}
                    className="h-9 px-3 py-2 text-xs"
                  >
                    {col.title}
                  </TableHead>
                ))}
              </TableRow>
            </TableHeader>
            <TableBody>
              {dataSource.length === 0 ? (
                <TableRow className="hover:bg-transparent">
                  <TableCell
                    colSpan={Math.max(1, columns.length)}
                    className="py-6 text-center text-xs text-muted-foreground"
                  >
                    暂无明细行，点击下方按钮添加
                  </TableCell>
                </TableRow>
              ) : (
                dataSource.map((_, rowIndex) => (
                  <ArrayTableRowContext.Provider
                    key={rowIndex}
                    value={{ index: rowIndex }}
                  >
                    <TableRow className="hover:bg-muted/30">
                      {columns.map((col) => (
                        <TableCell
                          key={col.key}
                          style={{
                            width: col.width,
                            textAlign: col.align,
                          }}
                          className="px-3 py-2 align-top"
                        >
                          <RecursionField
                            schema={col.schema}
                            name={rowIndex}
                            onlyRenderProperties
                          />
                        </TableCell>
                      ))}
                    </TableRow>
                  </ArrayTableRowContext.Provider>
                ))
              )}
            </TableBody>
          </Table>
        </div>
        {additions.map(({ key, schema: addSchema }) => (
          <RecursionField key={key} schema={addSchema} name={key} />
        ))}
      </div>
    </ArrayTableContext.Provider>
  );
});

type ArrayTableComponent = typeof BaseArrayTable & {
  Column: typeof ArrayTableColumn;
  Index: typeof ArrayTableIndex;
  Addition: typeof ArrayTableAddition;
  Remove: typeof ArrayTableRemove;
};

export const ArrayTable: ArrayTableComponent = Object.assign(BaseArrayTable, {
  Column: ArrayTableColumn,
  Index: ArrayTableIndex,
  Addition: ArrayTableAddition,
  Remove: ArrayTableRemove,
});
