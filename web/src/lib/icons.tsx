import {
  BarChart3,
  Bell,
  BookOpen,
  Building2,
  CheckCircle2,
  Circle,
  Cloud,
  Code2,
  Database,
  File,
  FileCheck,
  FilePenLine,
  FileText,
  Folder,
  Globe,
  Home,
  IdCard,
  KeyRound,
  LayoutDashboard,
  LayoutGrid,
  LineChart,
  Link,
  List,
  Lock,
  Menu,
  Monitor,
  Network,
  PieChart,
  Printer,
  Settings,
  Share2,
  ShieldCheck,
  Smartphone,
  Table2,
  Tag,
  Tags,
  User,
  Users,
  Wrench,
  type LucideIcon,
} from 'lucide-react';
import { createElement } from 'react';
import { cn } from '@/lib/utils';

const ANTD_TO_LUCIDE_ICON_MAP: Record<string, LucideIcon> = {
  SettingOutlined: Settings,
  ApartmentOutlined: Building2,
  ClusterOutlined: Network,
  IdcardOutlined: IdCard,
  IdCardOutlined: IdCard,
  UserOutlined: User,
  TeamOutlined: Users,
  MenuOutlined: Menu,
  BookOutlined: BookOpen,
  FileTextOutlined: FileText,
  AppstoreOutlined: LayoutGrid,
  FormOutlined: FilePenLine,
  PrinterOutlined: Printer,
  FileDoneOutlined: FileCheck,
  DashboardOutlined: LayoutDashboard,
  TableOutlined: Table2,
  HomeOutlined: Home,
  DatabaseOutlined: Database,
  SafetyCertificateOutlined: ShieldCheck,
  LockOutlined: Lock,
  KeyOutlined: KeyRound,
  AuditOutlined: ShieldCheck,
  BarsOutlined: List,
  UnorderedListOutlined: List,
  FolderOutlined: Folder,
  FileOutlined: File,
  TagOutlined: Tag,
  TagsOutlined: Tags,
  BellOutlined: Bell,
  CloudOutlined: Cloud,
  CodeOutlined: Code2,
  PieChartOutlined: PieChart,
  BarChartOutlined: BarChart3,
  LineChartOutlined: LineChart,
  ToolOutlined: Wrench,
  DesktopOutlined: Monitor,
  MobileOutlined: Smartphone,
  GlobalOutlined: Globe,
  ShareAltOutlined: Share2,
  LinkOutlined: Link,
  CheckCircleOutlined: CheckCircle2,
  // Direct Lucide-friendly aliases
  Settings,
  Building2,
  Network,
  IdCard,
  User,
  Users,
  Menu,
  BookOpen,
  FileText,
  LayoutGrid,
  FilePenLine,
  Printer,
  FileCheck,
  LayoutDashboard,
  Table2,
  ShieldCheck,
  Home,
  Database,
};

export interface MenuIconProps {
  name?: string | null;
  className?: string;
}

function resolveMenuIcon(name?: string | null): LucideIcon {
  if (!name) {
    return Circle;
  }
  const trimmed = name.trim();
  return ANTD_TO_LUCIDE_ICON_MAP[trimmed] ?? FileText;
}

export function MenuIcon({ name, className }: MenuIconProps) {
  return createElement(resolveMenuIcon(name), {
    className: cn('h-4 w-4 shrink-0', className),
    'aria-hidden': true,
  });
}
