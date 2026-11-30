import * as React from 'react';
import { ChevronDown, ChevronRight, Search, X } from 'lucide-react';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
import { cn } from '@/lib/utils';

export interface TreeNodeData {
  key: string;
  label: React.ReactNode;
  searchText?: string;
  disabled?: boolean;
  children?: readonly TreeNodeData[];
}

export interface TreeViewProps {
  nodes: readonly TreeNodeData[];
  selectedKey?: string | null;
  onSelect?: (key: string, node: TreeNodeData) => void;
  checkable?: boolean;
  checkedKeys?: readonly string[];
  onCheckedChange?: (keys: string[]) => void;
  /** When true, parent and child checkboxes toggle independently. Default: false (cascade). */
  checkStrictly?: boolean;
  searchable?: boolean;
  searchPlaceholder?: string;
  defaultExpandAll?: boolean;
  defaultExpandedKeys?: readonly string[];
  emptyText?: string;
  className?: string;
}

function collectDescendantKeys(node: TreeNodeData): string[] {
  const keys: string[] = [];
  const walk = (item: TreeNodeData) => {
    keys.push(item.key);
    item.children?.forEach(walk);
  };
  walk(node);
  return keys;
}

function getLabelText(node: TreeNodeData): string {
  if (node.searchText) {
    return node.searchText;
  }
  return typeof node.label === 'string' || typeof node.label === 'number'
    ? String(node.label)
    : node.key;
}

function filterTreeNodes(nodes: readonly TreeNodeData[], query: string): TreeNodeData[] {
  const q = query.trim().toLowerCase();
  if (!q) {
    return [...nodes];
  }
  const result: TreeNodeData[] = [];
  for (const node of nodes) {
    const filteredChildren = node.children ? filterTreeNodes(node.children, q) : [];
    const selfMatches = getLabelText(node).toLowerCase().includes(q);
    if (selfMatches || filteredChildren.length > 0) {
      result.push({
        ...node,
        children: filteredChildren.length > 0 ? filteredChildren : node.children,
      });
    }
  }
  return result;
}

export function TreeView({
  nodes,
  selectedKey,
  onSelect,
  checkable = false,
  checkedKeys = [],
  onCheckedChange,
  checkStrictly = false,
  searchable = false,
  searchPlaceholder = '搜索节点...',
  defaultExpandAll = true,
  defaultExpandedKeys,
  emptyText = '暂无数据',
  className,
}: TreeViewProps) {
  const [search, setSearch] = React.useState('');
  const [expandedOverrides, setExpandedOverrides] = React.useState<Record<string, boolean>>({});
  const defaultExpandedSet = React.useMemo(
    () => (defaultExpandedKeys ? new Set(defaultExpandedKeys) : null),
    [defaultExpandedKeys],
  );

  const isNodeExpanded = (key: string) => {
    if (key in expandedOverrides) {
      return Boolean(expandedOverrides[key]);
    }
    if (defaultExpandedSet) {
      return defaultExpandedSet.has(key);
    }
    return defaultExpandAll;
  };

  const checkedSet = React.useMemo(() => new Set(checkedKeys), [checkedKeys]);

  const visibleNodes = React.useMemo(
    () => (searchable && search ? filterTreeNodes(nodes, search) : nodes),
    [nodes, searchable, search],
  );

  const toggleExpand = (key: string) => {
    setExpandedOverrides((prev) => ({
      ...prev,
      [key]: !isNodeExpanded(key),
    }));
  };

  const getCheckState = (node: TreeNodeData): boolean | 'indeterminate' => {
    if (checkStrictly || !node.children?.length) {
      return checkedSet.has(node.key);
    }
    const descendants = collectDescendantKeys(node);
    const checkedCount = descendants.filter((k) => checkedSet.has(k)).length;
    if (checkedCount === 0) {
      return false;
    }
    if (checkedCount === descendants.length) {
      return true;
    }
    return 'indeterminate';
  };

  const handleCheckToggle = (node: TreeNodeData) => {
    if (!onCheckedChange || node.disabled) {
      return;
    }
    const next = new Set(checkedSet);
    if (checkStrictly) {
      if (next.has(node.key)) {
        next.delete(node.key);
      } else {
        next.add(node.key);
      }
      onCheckedChange(Array.from(next));
      return;
    }

    const targets = collectDescendantKeys(node);
    const currentlyAllChecked = targets.every((k) => next.has(k));
    if (currentlyAllChecked) {
      targets.forEach((k) => next.delete(k));
    } else {
      targets.forEach((k) => next.add(k));
    }
    onCheckedChange(Array.from(next));
  };

  const renderNode = (node: TreeNodeData, depth: number) => {
    const hasChildren = Boolean(node.children && node.children.length > 0);
    const isExpanded = search.trim() ? true : isNodeExpanded(node.key);
    const isSelected = selectedKey === node.key;

    return (
      <div key={node.key} role="treeitem" aria-expanded={hasChildren ? isExpanded : undefined}>
        <div
          className={cn(
            'flex items-center gap-1.5 rounded-md px-2 py-1.5 text-sm transition-colors',
            isSelected
              ? 'bg-primary/10 font-medium text-primary'
              : 'hover:bg-muted/70 text-foreground',
            node.disabled && 'opacity-50 pointer-events-none',
          )}
          style={{ paddingLeft: `${depth * 18 + 8}px` }}
        >
          <button
            type="button"
            aria-label={isExpanded ? '折叠' : '展开'}
            onClick={() => hasChildren && toggleExpand(node.key)}
            className={cn(
              'flex h-5 w-5 shrink-0 items-center justify-center rounded hover:bg-muted cursor-pointer',
              !hasChildren && 'invisible pointer-events-none',
            )}
          >
            {isExpanded ? (
              <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
            ) : (
              <ChevronRight className="h-3.5 w-3.5 text-muted-foreground" />
            )}
          </button>

          {checkable ? (
            <Checkbox
              checked={getCheckState(node)}
              onCheckedChange={() => handleCheckToggle(node)}
              disabled={node.disabled}
              aria-label={getLabelText(node)}
            />
          ) : null}

          <button
            type="button"
            disabled={node.disabled}
            onClick={() => onSelect?.(node.key, node)}
            className="flex-1 truncate text-left cursor-pointer"
          >
            {node.label}
          </button>
        </div>

        {hasChildren && isExpanded ? (
          <div role="group">
            {node.children!.map((child) => renderNode(child, depth + 1))}
          </div>
        ) : null}
      </div>
    );
  };

  return (
    <div className={cn('flex flex-col gap-2', className)} role="tree">
      {searchable ? (
        <div className="relative">
          <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
          <Input
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder={searchPlaceholder}
            className="h-8 pl-8 text-xs"
          />
        </div>
      ) : null}

      {visibleNodes.length === 0 ? (
        <div className="py-6 text-center text-xs text-muted-foreground">{emptyText}</div>
      ) : (
        <div className="space-y-0.5">
          {visibleNodes.map((node) => renderNode(node, 0))}
        </div>
      )}
    </div>
  );
}

export interface TreeSelectProps {
  nodes: readonly TreeNodeData[];
  value?: string | null;
  onChange?: (value: string | null) => void;
  placeholder?: string;
  allowClear?: boolean;
  disabled?: boolean;
  searchable?: boolean;
  className?: string;
}

function findNodeLabel(nodes: readonly TreeNodeData[], key?: string | null): React.ReactNode | null {
  if (!key) {
    return null;
  }
  for (const node of nodes) {
    if (node.key === key) {
      return node.label;
    }
    if (node.children?.length) {
      const found = findNodeLabel(node.children, key);
      if (found) {
        return found;
      }
    }
  }
  return null;
}

export function TreeSelect({
  nodes,
  value,
  onChange,
  placeholder = '请选择',
  allowClear = true,
  disabled = false,
  searchable = true,
  className,
}: TreeSelectProps) {
  const [open, setOpen] = React.useState(false);
  const selectedLabel = React.useMemo(() => findNodeLabel(nodes, value), [nodes, value]);

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          type="button"
          disabled={disabled}
          className={cn(
            'flex h-9 w-full items-center justify-between gap-2 rounded-md border border-input bg-background px-3 py-2 text-sm shadow-xs transition-colors hover:bg-muted/30 focus-visible:border-ring focus-visible:ring-2 focus-visible:ring-ring/25 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50 cursor-pointer',
            className,
          )}
        >
          <span className={cn('truncate', !selectedLabel && 'text-muted-foreground')}>
            {selectedLabel ?? placeholder}
          </span>
          <span className="flex items-center gap-1 shrink-0">
            {allowClear && value ? (
              <span
                role="button"
                aria-label="清除选择"
                onClick={(e) => {
                  e.stopPropagation();
                  onChange?.(null);
                }}
                className="rounded p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground"
              >
                <X className="h-3.5 w-3.5" />
              </span>
            ) : null}
            <ChevronDown className="h-4 w-4 text-muted-foreground" />
          </span>
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-72 p-2.5">
        <div className="max-h-64 overflow-y-auto">
          <TreeView
            nodes={nodes}
            selectedKey={value}
            searchable={searchable}
            onSelect={(key) => {
              onChange?.(key);
              setOpen(false);
            }}
          />
        </div>
      </PopoverContent>
    </Popover>
  );
}
