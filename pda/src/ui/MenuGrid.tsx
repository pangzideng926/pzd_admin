import type { LucideIcon } from 'lucide-react';

export interface MenuTile {
  code: string;
  title: string;
  icon: LucideIcon;
  badge?: number;
  badgeTestId?: string;
  testId?: string;
  onClick: () => void;
}

export function MenuGrid({ tiles }: { tiles: MenuTile[] }) {
  return (
    <div className="grid grid-cols-3 gap-y-3.5 px-1.5 pt-3.5 pb-2">
      {tiles.map((tile) => {
        const Icon = tile.icon;
        return (
          <button
            key={tile.code}
            type="button"
            data-testid={tile.testId}
            onClick={tile.onClick}
            className="relative text-center text-sm text-pda-title"
          >
            <span className="relative mx-auto mb-1.5 flex h-[46px] w-[46px] items-center justify-center rounded-[10px] bg-pda-primary-soft text-pda-primary">
              <Icon className="h-5 w-5" />
              {tile.badge && tile.badge > 0 ? (
                <span
                  data-testid={tile.badgeTestId}
                  className="absolute -top-1 left-[calc(50%+14px)] rounded-lg bg-pda-danger px-1 text-[10px] leading-4 font-bold text-white"
                >
                  {tile.badge}
                </span>
              ) : null}
            </span>
            <span className="block leading-tight">{tile.title}</span>
          </button>
        );
      })}
    </div>
  );
}
