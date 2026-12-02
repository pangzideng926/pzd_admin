import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { DataTable, type ColumnDef } from './DataTable';

interface SampleRow {
  id: string;
  name: string;
  score: number;
  children?: SampleRow[];
}

const columns: ColumnDef<SampleRow>[] = [
  {
    accessorKey: 'name',
    header: '名称',
    enableSorting: true,
  },
  {
    accessorKey: 'score',
    header: '分值',
    enableSorting: true,
  },
];

describe('DataTable', () => {
  it('supports client-side pagination and server-side pagination callbacks', () => {
    const rows: SampleRow[] = Array.from({ length: 12 }, (_, idx) => ({
      id: String(idx + 1),
      name: `项目 ${idx + 1}`,
      score: idx + 1,
    }));

    render(<DataTable data={rows} columns={columns} pageSize={5} />);
    expect(screen.getByText('项目 1')).toBeInTheDocument();
    expect(screen.queryByText('项目 6')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: '下一页' }));
    expect(screen.getByText('项目 6')).toBeInTheDocument();

    const onPageChange = vi.fn();
    render(
      <DataTable
        data={rows.slice(0, 5)}
        columns={columns}
        page={1}
        pageSize={5}
        total={20}
        onPageChange={onPageChange}
      />,
    );
    const nextButtons = screen.getAllByRole('button', { name: '下一页' });
    fireEvent.click(nextButtons[1]!);
    expect(onPageChange).toHaveBeenCalledWith(2, 5);
  });

  it('supports client-side and server-side sorting', () => {
    const rows: SampleRow[] = [
      { id: '1', name: 'Beta', score: 20 },
      { id: '2', name: 'Alpha', score: 10 },
    ];

    const { unmount } = render(
      <DataTable data={rows} columns={columns} showPagination={false} />,
    );
    fireEvent.click(screen.getByRole('button', { name: '分值' }));
    const bodyCells = screen.getAllByRole('cell');
    expect(bodyCells[0]).toHaveTextContent('Alpha');
    unmount();

    const onSortChange = vi.fn();
    render(<DataTable data={rows} columns={columns} onSortChange={onSortChange} />);

    fireEvent.click(screen.getByRole('button', { name: '分值' }));
    expect(onSortChange).toHaveBeenCalledWith('score', false);

    fireEvent.click(screen.getByRole('button', { name: '分值' }));
    expect(onSortChange).toHaveBeenCalledWith('score', true);
  });

  it('supports row selection and select-all', () => {
    const rows: SampleRow[] = [
      { id: 'r1', name: '第一行', score: 1 },
      { id: 'r2', name: '第二行', score: 2 },
    ];
    const onSelectionChange = vi.fn();

    render(
      <DataTable
        data={rows}
        columns={columns}
        selectedRowKeys={[]}
        onSelectionChange={onSelectionChange}
      />,
    );

    fireEvent.click(screen.getByRole('checkbox', { name: '选择行 r1' }));
    expect(onSelectionChange).toHaveBeenCalledWith(['r1'], [rows[0]]);

    fireEvent.click(screen.getByRole('checkbox', { name: '全选' }));
    expect(onSelectionChange).toHaveBeenLastCalledWith(['r1', 'r2'], rows);
  });

  it('supports tree row expansion', () => {
    const treeRows: SampleRow[] = [
      {
        id: 'parent-1',
        name: '总公司',
        score: 100,
        children: [{ id: 'child-1', name: '研发部', score: 80 }],
      },
    ];

    render(
      <DataTable
        data={treeRows}
        columns={columns}
        getSubRows={(row) => row.children}
        showPagination={false}
      />,
    );

    expect(screen.getByText('总公司')).toBeInTheDocument();
    expect(screen.queryByText('研发部')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: '展开子行' }));
    expect(screen.getByText('研发部')).toBeInTheDocument();
  });

  it('renders empty state centered outside horizontally scrollable wide table (#31)', () => {
    const wideCols: ColumnDef<SampleRow>[] = Array.from({ length: 14 }, (_, i) => ({
      accessorKey: i === 0 ? 'name' : 'score',
      id: `col_${i}`,
      header: `宽列${i + 1}`,
      size: 220,
    }));

    render(
      <DataTable
        data={[]}
        columns={wideCols}
        enableColumnResizing
        emptyText="当前条件下暂无单据"
        showPagination={false}
      />,
    );

    const emptyBox = screen.getByTestId('datatable-empty-state');
    expect(emptyBox).toHaveTextContent('当前条件下暂无单据');
    expect(emptyBox.closest('table')).toBeNull();
  });
});
