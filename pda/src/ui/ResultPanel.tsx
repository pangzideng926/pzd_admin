import { Check } from 'lucide-react';
import { Link } from 'react-router-dom';

export interface ResultLink {
  label: string;
  to: string;
}

export function ResultPanel({
  title,
  docNo,
  subtitle,
  rows,
  links,
  testId = 'pda-result-panel',
}: {
  title: string;
  docNo?: string | null;
  subtitle?: string;
  rows?: Array<{ label: string; value: string; emphasize?: boolean }>;
  links?: ResultLink[];
  testId?: string;
}) {
  return (
    <div data-testid={testId} role="status" className="pb-2">
      <div className="px-5 pt-9 text-center">
        <div className="mx-auto mb-3 flex h-16 w-16 items-center justify-center rounded-full bg-[#e8f6ee]">
          <Check className="h-8 w-8 text-pda-ok" />
        </div>
        <h2 className="text-xl font-bold">{title}</h2>
        {docNo ? <div className="mt-1.5 text-[22px] font-bold tracking-wide text-pda-primary">{docNo}</div> : null}
        {subtitle ? <div className="text-[13px] text-pda-muted">{subtitle}</div> : null}
      </div>
      {rows && rows.length > 0 ? (
        <div className="mx-3.5 mt-2 overflow-hidden rounded-lg border border-[#eef0f3]">
          {rows.map((row) => (
            <div key={row.label} className="flex items-center justify-between border-b border-[#f3f3f3] px-3 py-2 text-sm last:border-b-0">
              <span className="text-pda-body">{row.label}</span>
              <b className={row.emphasize ? 'font-semibold text-[#c2410c]' : 'font-medium text-pda-title'}>{row.value}</b>
            </div>
          ))}
        </div>
      ) : null}
      {links && links.length > 0 ? (
        <div className="mx-3.5 mt-2 space-y-2">
          {links.map((link) => (
            <Link
              key={link.to + link.label}
              to={link.to}
              className="flex h-11 items-center justify-center rounded-pda border border-pda-primary bg-pda-primary-soft text-base font-semibold text-pda-primary"
            >
              {link.label}
            </Link>
          ))}
        </div>
      ) : null}
    </div>
  );
}
