import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  ChevronDown,
  ChevronRight,
  ChevronsDownUp,
  ChevronsUpDown,
  Loader2,
  Search,
  X,
} from 'lucide-react';
import { actionApi } from '@/app/http';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { cn } from '@/lib/utils';
import { MenuType, type ActionDictDto, type MenuTreeNode } from '@/shared/api/types';
import {
  BUILTIN_PERMISSION_ACTIONS,
  parsePermissionAction,
} from '@/shared/auth/permissions';

export interface RolePermissionMatrixProps {
  menuTree: readonly MenuTreeNode[];
  value: readonly string[];
  onChange: (nextMenuIds: string[]) => void;
  loading?: boolean;
  actions?: readonly ActionDictDto[];
}

interface MatrixMenuRow {
  kind: 'menu';
  id: string;
  title: string;
  permissionCode?: string | null;
  ancestorDirIds: string[];
  depth: number;
  parentDirId: string | null;
  selectButtonIds: string[];
  actionButtons: Record<string, MenuTreeNode[]>;
  standaloneButtons: MenuTreeNode[];
  allButtonIds: string[];
  allSelectableIds: string[];
  searchText: string;
}

interface MatrixDirRow {
  kind: 'dir';
  id: string;
  title: string;
  ancestorDirIds: string[];
  depth: number;
  parentDirId: string | null;
  descendantMenuIds: string[];
  descendantAllSelectableIds: string[];
}

type MatrixRow = MatrixDirRow | MatrixMenuRow;

function buildMatrixRows(nodes: readonly MenuTreeNode[]): {
  rows: MatrixRow[];
  menuRows: MatrixMenuRow[];
  dirRows: MatrixDirRow[];
} {
  const rows: MatrixRow[] = [];
  const menuRows: MatrixMenuRow[] = [];
  const dirRows: MatrixDirRow[] = [];

  const collectButtonsForMenu = (
    menuNode: MenuTreeNode,
    ancestorDirIds: string[],
    depth: number,
    parentDirId: string | null,
  ): MatrixMenuRow => {
    const selectButtonIds: string[] = [];
    const actionButtons: Record<string, MenuTreeNode[]> = {};
    const standaloneButtons: MenuTreeNode[] = [];
    const allButtonIds: string[] = [];
    const searchParts = [menuNode.title, menuNode.permissionCode ?? ''];

    const walkButtons = (children?: readonly MenuTreeNode[]) => {
      if (!children) return;
      for (const child of children) {
        if (child.type === MenuType.Button) {
          allButtonIds.push(child.id);
          searchParts.push(child.title, child.permissionCode ?? '');
          const parsed = parsePermissionAction(child.permissionCode);
          if (!parsed) {
            standaloneButtons.push(child);
          } else if (parsed.action === 'standalone') {
            standaloneButtons.push(child);
          } else if (parsed.action === 'select') {
            selectButtonIds.push(child.id);
          } else {
            if (!actionButtons[parsed.action]) {
              actionButtons[parsed.action] = [];
            }
            actionButtons[parsed.action].push(child);
          }
        }
        if (child.children && child.children.length > 0) {
          walkButtons(child.children);
        }
      }
    };

    walkButtons(menuNode.children);

    const row: MatrixMenuRow = {
      kind: 'menu',
      id: menuNode.id,
      title: menuNode.title,
      permissionCode: menuNode.permissionCode,
      ancestorDirIds,
      depth,
      parentDirId,
      selectButtonIds,
      actionButtons,
      standaloneButtons,
      allButtonIds,
      allSelectableIds: [menuNode.id, ...allButtonIds],
      searchText: searchParts.join(' ').toLowerCase(),
    };
    return row;
  };

  const walk = (
    items: readonly MenuTreeNode[],
    ancestorDirIds: string[],
    depth: number,
    parentDirId: string | null,
  ): { menuIds: string[]; selectableIds: string[] } => {
    const collectedMenuIds: string[] = [];
    const collectedSelectableIds: string[] = [];

    for (const node of items) {
      if (node.type === MenuType.Directory) {
        const dirRow: MatrixDirRow = {
          kind: 'dir',
          id: node.id,
          title: node.title,
          ancestorDirIds,
          depth,
          parentDirId,
          descendantMenuIds: [],
          descendantAllSelectableIds: [],
        };
        rows.push(dirRow);
        dirRows.push(dirRow);

        const sub = node.children
          ? walk(node.children, [...ancestorDirIds, node.id], depth + 1, node.id)
          : { menuIds: [], selectableIds: [] };

        dirRow.descendantMenuIds = sub.menuIds;
        dirRow.descendantAllSelectableIds = sub.selectableIds;
        collectedMenuIds.push(...sub.menuIds);
        collectedSelectableIds.push(...sub.selectableIds);
      } else if (node.type === MenuType.Menu) {
        const menuRow = collectButtonsForMenu(node, ancestorDirIds, depth, parentDirId);
        rows.push(menuRow);
        menuRows.push(menuRow);
        collectedMenuIds.push(menuRow.id);
        collectedSelectableIds.push(...menuRow.allSelectableIds);
      }
    }

    return { menuIds: collectedMenuIds, selectableIds: collectedSelectableIds };
  };

  walk(nodes, [], 0, null);
  return { rows, menuRows, dirRows };
}

function normalizeMatrixMenuIds(
  menuRows: readonly MatrixMenuRow[],
  candidateSet: ReadonlySet<string>,
): string[] {
  const result = new Set<string>();

  for (const row of menuRows) {
    const checkedButtons = row.allButtonIds.filter((id) => candidateSet.has(id));
    const menuChecked = candidateSet.has(row.id) || checkedButtons.length > 0;
    if (!menuChecked) {
      continue;
    }

    result.add(row.id);
    for (const selBtnId of row.selectButtonIds) {
      if (candidateSet.has(row.id) || candidateSet.has(selBtnId)) {
        result.add(selBtnId);
      }
    }
    for (const btnId of checkedButtons) {
      result.add(btnId);
    }
    for (const dirId of row.ancestorDirIds) {
      result.add(dirId);
    }
  }

  return Array.from(result);
}

function getTriState(
  ids: readonly string[],
  selectedSet: ReadonlySet<string>,
): boolean | 'indeterminate' {
  if (ids.length === 0) return false;
  let checkedCount = 0;
  for (const id of ids) {
    if (selectedSet.has(id)) {
      checkedCount += 1;
    }
  }
  if (checkedCount === 0) return false;
  if (checkedCount === ids.length) return true;
  return 'indeterminate';
}

export function RolePermissionMatrix({
  menuTree,
  value,
  onChange,
  loading = false,
  actions,
}: RolePermissionMatrixProps) {
  const [keyword, setKeyword] = useState('');
  const [collapsedDirIds, setCollapsedDirIds] = useState<Set<string>>(
    () => new Set(),
  );

  const actionsQuery = useQuery({
    queryKey: ['actions', 'dict'],
    queryFn: async () => {
      if (!actionApi?.list) {
        return [] as ActionDictDto[];
      }
      try {
        const res = await actionApi.list();
        return Array.isArray(res) ? res : [];
      } catch {
        return [] as ActionDictDto[];
      }
    },
    enabled: !actions,
    staleTime: 5 * 60 * 1000,
  });

  const actionColumns = useMemo<readonly ActionDictDto[]>(() => {
    const source =
      actions && actions.length > 0
        ? actions
        : actionsQuery.data && actionsQuery.data.length > 0
          ? actionsQuery.data
          : BUILTIN_PERMISSION_ACTIONS;

    return [...source].sort((a, b) => a.sort - b.sort);
  }, [actions, actionsQuery.data]);

  const { rows, menuRows, dirRows } = useMemo(
    () => buildMatrixRows(menuTree),
    [menuTree],
  );

  const selectedSet = useMemo(() => new Set(value), [value]);

  const normalizedKeyword = keyword.trim().toLowerCase();

  const { visibleRows, visibleMenuRows } = useMemo(() => {
    if (!normalizedKeyword) {
      const nextVisible: MatrixRow[] = [];
      for (const row of rows) {
        const hasCollapsedAncestor = row.ancestorDirIds.some((id) =>
          collapsedDirIds.has(id),
        );
        if (hasCollapsedAncestor) {
          continue;
        }
        nextVisible.push(row);
      }
      return {
        visibleRows: nextVisible,
        visibleMenuRows: nextVisible.filter(
          (r): r is MatrixMenuRow => r.kind === 'menu',
        ),
      };
    }

    const dirTitleById = new Map(dirRows.map((d) => [d.id, d.title.toLowerCase()]));
    const matchingMenuIds = new Set<string>();
    const visibleDirIds = new Set<string>();

    for (const row of menuRows) {
      const matchesSelf = row.searchText.includes(normalizedKeyword);
      const matchesAncestor = row.ancestorDirIds.some((id) =>
        (dirTitleById.get(id) ?? '').includes(normalizedKeyword),
      );
      if (matchesSelf || matchesAncestor) {
        matchingMenuIds.add(row.id);
        for (const dirId of row.ancestorDirIds) {
          visibleDirIds.add(dirId);
        }
      }
    }

    const filtered: MatrixRow[] = [];
    for (const row of rows) {
      if (row.kind === 'dir' && visibleDirIds.has(row.id)) {
        filtered.push(row);
      } else if (row.kind === 'menu' && matchingMenuIds.has(row.id)) {
        filtered.push(row);
      }
    }

    return {
      visibleRows: filtered,
      visibleMenuRows: filtered.filter(
        (r): r is MatrixMenuRow => r.kind === 'menu',
      ),
    };
  }, [rows, menuRows, dirRows, collapsedDirIds, normalizedKeyword]);

  const commitSet = (nextSet: Set<string>) => {
    onChange(normalizeMatrixMenuIds(menuRows, nextSet));
  };

  const handleToggleSelectCell = (row: MatrixMenuRow) => {
    const next = new Set(selectedSet);
    const isChecked = next.has(row.id);
    if (isChecked) {
      next.delete(row.id);
      for (const btnId of row.allButtonIds) {
        next.delete(btnId);
      }
    } else {
      next.add(row.id);
      for (const btnId of row.selectButtonIds) {
        next.add(btnId);
      }
    }
    commitSet(next);
  };

  const handleToggleActionCell = (row: MatrixMenuRow, actionCode: string) => {
    const buttons = row.actionButtons[actionCode] ?? [];
    if (buttons.length === 0) return;

    const btnIds = buttons.map((b) => b.id);
    const allChecked = btnIds.every((id) => selectedSet.has(id));
    const next = new Set(selectedSet);

    if (allChecked) {
      for (const id of btnIds) {
        next.delete(id);
      }
    } else {
      next.add(row.id);
      for (const selBtnId of row.selectButtonIds) {
        next.add(selBtnId);
      }
      for (const id of btnIds) {
        next.add(id);
      }
    }
    commitSet(next);
  };

  const handleToggleStandaloneBtn = (row: MatrixMenuRow, btnId: string) => {
    const next = new Set(selectedSet);
    if (next.has(btnId)) {
      next.delete(btnId);
    } else {
      next.add(btnId);
      next.add(row.id);
      for (const selBtnId of row.selectButtonIds) {
        next.add(selBtnId);
      }
    }
    commitSet(next);
  };

  const handleToggleRowAll = (row: MatrixMenuRow) => {
    const allChecked = row.allSelectableIds.every((id) => selectedSet.has(id));
    const next = new Set(selectedSet);
    if (allChecked) {
      for (const id of row.allSelectableIds) {
        next.delete(id);
      }
    } else {
      for (const id of row.allSelectableIds) {
        next.add(id);
      }
    }
    commitSet(next);
  };

  const handleToggleDirAll = (dir: MatrixDirRow) => {
    if (dir.descendantAllSelectableIds.length === 0) return;
    const allChecked = dir.descendantAllSelectableIds.every((id) =>
      selectedSet.has(id),
    );
    const next = new Set(selectedSet);
    if (allChecked) {
      for (const id of dir.descendantAllSelectableIds) {
        next.delete(id);
      }
    } else {
      for (const id of dir.descendantAllSelectableIds) {
        next.add(id);
      }
    }
    commitSet(next);
  };

  const handleToggleColumnAll = (actionCode: string) => {
    if (actionCode === 'select') {
      const targetIds = visibleMenuRows.map((r) => r.id);
      if (targetIds.length === 0) return;
      const allChecked = targetIds.every((id) => selectedSet.has(id));
      const next = new Set(selectedSet);
      if (allChecked) {
        for (const row of visibleMenuRows) {
          for (const id of row.allSelectableIds) {
            next.delete(id);
          }
        }
      } else {
        for (const row of visibleMenuRows) {
          next.add(row.id);
          for (const selBtnId of row.selectButtonIds) {
            next.add(selBtnId);
          }
        }
      }
      commitSet(next);
      return;
    }

    const matchingRows = visibleMenuRows.filter(
      (r) => (r.actionButtons[actionCode]?.length ?? 0) > 0,
    );
    if (matchingRows.length === 0) return;

    const btnIds = matchingRows.flatMap((r) =>
      (r.actionButtons[actionCode] ?? []).map((b) => b.id),
    );
    const allChecked = btnIds.every((id) => selectedSet.has(id));
    const next = new Set(selectedSet);

    if (allChecked) {
      for (const id of btnIds) {
        next.delete(id);
      }
    } else {
      for (const row of matchingRows) {
        next.add(row.id);
        for (const selBtnId of row.selectButtonIds) {
          next.add(selBtnId);
        }
        for (const b of row.actionButtons[actionCode] ?? []) {
          next.add(b.id);
        }
      }
    }
    commitSet(next);
  };

  const handleToggleStandaloneColumnAll = () => {
    const matchingRows = visibleMenuRows.filter(
      (r) => r.standaloneButtons.length > 0,
    );
    if (matchingRows.length === 0) return;

    const btnIds = matchingRows.flatMap((r) =>
      r.standaloneButtons.map((b) => b.id),
    );
    const allChecked = btnIds.every((id) => selectedSet.has(id));
    const next = new Set(selectedSet);

    if (allChecked) {
      for (const id of btnIds) {
        next.delete(id);
      }
    } else {
      for (const row of matchingRows) {
        next.add(row.id);
        for (const selBtnId of row.selectButtonIds) {
          next.add(selBtnId);
        }
        for (const b of row.standaloneButtons) {
          next.add(b.id);
        }
      }
    }
    commitSet(next);
  };

  const handleSelectAllVisible = () => {
    const next = new Set(selectedSet);
    for (const row of visibleMenuRows) {
      for (const id of row.allSelectableIds) {
        next.add(id);
      }
    }
    commitSet(next);
  };

  const handleClearVisible = () => {
    if (!normalizedKeyword) {
      onChange([]);
      return;
    }
    const next = new Set(selectedSet);
    for (const row of visibleMenuRows) {
      for (const id of row.allSelectableIds) {
        next.delete(id);
      }
    }
    commitSet(next);
  };

  const allDirsCollapsed =
    dirRows.length > 0 && dirRows.every((d) => collapsedDirIds.has(d.id));

  const toggleAllDirs = () => {
    if (allDirsCollapsed) {
      setCollapsedDirIds(new Set());
    } else {
      setCollapsedDirIds(new Set(dirRows.map((d) => d.id)));
    }
  };

  const standaloneColumnIds = useMemo(
    () => visibleMenuRows.flatMap((r) => r.standaloneButtons.map((b) => b.id)),
    [visibleMenuRows],
  );

  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="relative w-64">
          <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
          <Input
            aria-label="过滤菜单权限"
            placeholder="过滤菜单名称或权限码..."
            className="h-8 pr-7 pl-8 text-xs"
            value={keyword}
            onChange={(e) => setKeyword(e.target.value)}
          />
          {keyword ? (
            <button
              type="button"
              aria-label="清空菜单过滤"
              onClick={() => setKeyword('')}
              className="absolute top-1/2 right-2 -translate-y-1/2 cursor-pointer rounded p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground"
            >
              <X className="h-3 w-3" />
            </button>
          ) : null}
        </div>

        <div className="flex items-center gap-1">
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary"
            onClick={handleSelectAllVisible}
          >
            全选
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary"
            onClick={handleClearVisible}
          >
            清空
          </Button>
          {dirRows.length > 0 ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="h-7 px-2 text-xs text-primary"
              onClick={toggleAllDirs}
            >
              {allDirsCollapsed ? (
                <>
                  <ChevronsUpDown className="mr-1 h-3.5 w-3.5" />
                  展开
                </>
              ) : (
                <>
                  <ChevronsDownUp className="mr-1 h-3.5 w-3.5" />
                  折叠
                </>
              )}
            </Button>
          ) : null}
        </div>
      </div>

      <div className="max-h-[420px] overflow-auto rounded-lg border border-border bg-background">
        {loading ? (
          <div className="flex items-center justify-center gap-2 py-10 text-xs text-muted-foreground">
            <Loader2 className="h-4 w-4 animate-spin" />
            <span>正在加载菜单权限矩阵...</span>
          </div>
        ) : visibleRows.length === 0 ? (
          <div className="py-10 text-center text-xs text-muted-foreground">
            {normalizedKeyword ? '未找到匹配的菜单或权限' : '暂无可分配菜单'}
          </div>
        ) : (
          <table
            aria-label="角色权限矩阵"
            className="w-full border-collapse text-xs"
          >
            <thead className="sticky top-0 z-10 border-b border-border bg-muted/90 backdrop-blur-xs">
              <tr>
                <th className="min-w-[160px] px-3 py-2 text-left font-medium text-foreground">
                  菜单功能
                </th>
                {actionColumns.map((col) => {
                  const colTargetIds =
                    col.code === 'select'
                      ? visibleMenuRows.map((r) => r.id)
                      : visibleMenuRows.flatMap((r) =>
                          (r.actionButtons[col.code] ?? []).map((b) => b.id),
                        );
                  const colState = getTriState(colTargetIds, selectedSet);
                  return (
                    <th
                      key={col.code}
                      className="min-w-[68px] px-2 py-2 text-center font-medium text-foreground"
                    >
                      <div className="flex flex-col items-center gap-1">
                        <span className="whitespace-nowrap">{col.name}</span>
                        <Checkbox
                          aria-label={`全选列-${col.name}`}
                          checked={colState}
                          disabled={colTargetIds.length === 0}
                          onCheckedChange={() => handleToggleColumnAll(col.code)}
                        />
                      </div>
                    </th>
                  );
                })}
                <th className="min-w-[140px] px-3 py-2 text-left font-medium text-foreground">
                  <div className="flex items-center gap-1.5">
                    <Checkbox
                      aria-label="全选列-独立权限"
                      checked={getTriState(standaloneColumnIds, selectedSet)}
                      disabled={standaloneColumnIds.length === 0}
                      onCheckedChange={handleToggleStandaloneColumnAll}
                    />
                    <span>独立权限</span>
                  </div>
                </th>
              </tr>
            </thead>
            <tbody className="divide-y divide-border">
              {visibleRows.map((row) => {
                if (row.kind === 'dir') {
                  const isCollapsed =
                    !normalizedKeyword && collapsedDirIds.has(row.id);
                  const dirState = getTriState(
                    row.descendantAllSelectableIds,
                    selectedSet,
                  );
                  return (
                    <tr
                      key={`dir-${row.id}`}
                      className="bg-muted/40 hover:bg-muted/60"
                    >
                      <td
                        colSpan={actionColumns.length + 2}
                        className="px-3 py-1.5"
                      >
                        <div
                          className="flex items-center gap-2"
                          style={{ paddingLeft: `${row.depth * 16}px` }}
                        >
                          <button
                            type="button"
                            aria-label={
                              isCollapsed
                                ? `展开目录-${row.title}`
                                : `折叠目录-${row.title}`
                            }
                            onClick={() => {
                              setCollapsedDirIds((prev) => {
                                const next = new Set(prev);
                                if (next.has(row.id)) next.delete(row.id);
                                else next.add(row.id);
                                return next;
                              });
                            }}
                            className="inline-flex h-5 w-5 cursor-pointer items-center justify-center rounded hover:bg-muted"
                          >
                            {isCollapsed ? (
                              <ChevronRight className="h-3.5 w-3.5 text-muted-foreground" />
                            ) : (
                              <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
                            )}
                          </button>
                          <Checkbox
                            aria-label={`全选目录-${row.title}`}
                            checked={dirState}
                            disabled={row.descendantAllSelectableIds.length === 0}
                            onCheckedChange={() => handleToggleDirAll(row)}
                          />
                          <span className="font-semibold text-foreground">
                            {row.title}
                          </span>
                          <Badge variant="indigo" className="px-1.5 py-0 text-[10px]">
                            目录
                          </Badge>
                        </div>
                      </td>
                    </tr>
                  );
                }

                const rowState = getTriState(row.allSelectableIds, selectedSet);
                return (
                  <tr
                    key={`menu-${row.id}`}
                    className="transition-colors hover:bg-muted/20"
                  >
                    <td className="px-3 py-2">
                      <div
                        className="flex items-center gap-2"
                        style={{ paddingLeft: `${Math.max(0, row.depth) * 16}px` }}
                      >
                        <Checkbox
                          aria-label={`全选行-${row.title}`}
                          checked={rowState}
                          onCheckedChange={() => handleToggleRowAll(row)}
                        />
                        <span className="font-medium text-foreground">
                          {row.title}
                        </span>
                      </div>
                    </td>

                    {actionColumns.map((col) => {
                      if (col.code === 'select') {
                        const checked = selectedSet.has(row.id);
                        return (
                          <td key={col.code} className="px-2 py-2 text-center">
                            <div className="flex justify-center">
                              <Checkbox
                                aria-label={`${row.title}-${col.name}`}
                                checked={checked}
                                onCheckedChange={() => handleToggleSelectCell(row)}
                              />
                            </div>
                          </td>
                        );
                      }

                      const buttons = row.actionButtons[col.code] ?? [];
                      if (buttons.length === 0) {
                        return (
                          <td
                            key={col.code}
                            className="px-2 py-2 text-center text-muted-foreground/50 select-none"
                          >
                            —
                          </td>
                        );
                      }

                      const cellState = getTriState(
                        buttons.map((b) => b.id),
                        selectedSet,
                      );
                      return (
                        <td key={col.code} className="px-2 py-2 text-center">
                          <div className="flex justify-center">
                            <Checkbox
                              aria-label={`${row.title}-${col.name}`}
                              checked={cellState}
                              onCheckedChange={() =>
                                handleToggleActionCell(row, col.code)
                              }
                            />
                          </div>
                        </td>
                      );
                    })}

                    <td className="px-3 py-2">
                      {row.standaloneButtons.length === 0 ? (
                        <span className="text-muted-foreground/50 select-none">
                          —
                        </span>
                      ) : (
                        <div className="flex flex-wrap items-center gap-1.5">
                          {row.standaloneButtons.map((btn) => {
                            const checked = selectedSet.has(btn.id);
                            return (
                              <label
                                key={btn.id}
                                className={cn(
                                  'inline-flex cursor-pointer items-center gap-1.5 rounded-md border px-2 py-0.5 text-[11px] transition-colors',
                                  checked
                                    ? 'border-primary/40 bg-primary/10 text-primary'
                                    : 'border-border bg-muted/30 text-foreground hover:bg-muted/60',
                                )}
                              >
                                <Checkbox
                                  aria-label={`${row.title}-独立权限-${btn.title}`}
                                  checked={checked}
                                  onCheckedChange={() =>
                                    handleToggleStandaloneBtn(row, btn.id)
                                  }
                                />
                                <span>{btn.title}</span>
                              </label>
                            );
                          })}
                        </div>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}
