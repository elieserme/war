/**
 * The icons of the app: Phosphor (@phosphor-icons/react), under the names the screens use.
 *
 * - duotone (the default): the icons that stand out, in the menu, titles, cards, empty states and
 *   buttons with a label; the second tone is the current color at 20%, so it follows the theme.
 * - bold: the small controls (arrows, carets, check, plus, minus, close, more, the spinner), where
 *   the duotone fill blurs at 16px; bold is about the stroke of the old lucide icons.
 * - fill: the dot of a radio or a menu item.
 *
 * A screen may pass weight to change one (<Star weight="fill" />). Every icon is 24px unless a
 * class sizes it, as lucide was (the buttons size their svg to 16px).
 */
import { forwardRef } from 'react';
import * as P from '@phosphor-icons/react';
import type { Icon, IconProps, IconWeight } from '@phosphor-icons/react';

export type IconComponent = Icon;
export type { IconProps, IconWeight };

function preset(Base: Icon, weight: IconWeight): Icon {
  const Preset = forwardRef<SVGSVGElement, IconProps>((props, ref) => <Base ref={ref} {...props} size={props.size ?? 24} weight={props.weight ?? weight} />);
  Preset.displayName = Base.displayName;
  return Preset;
}
const duotone = (Base: Icon) => preset(Base, 'duotone');
const bold = (Base: Icon) => preset(Base, 'bold');

// ---- the controls (bold)

export const ArrowDown = bold(P.ArrowDownIcon);
export const ArrowDownLeft = bold(P.ArrowDownLeftIcon);
export const ArrowLeft = bold(P.ArrowLeftIcon);
export const ArrowRight = bold(P.ArrowRightIcon);
export const ArrowUp = bold(P.ArrowUpIcon);
export const ArrowUpRight = bold(P.ArrowUpRightIcon);
export const Check = bold(P.CheckIcon);
export const CheckIcon = Check;
export const CheckCheck = bold(P.ChecksIcon);
export const ChevronDown = bold(P.CaretDownIcon);
export const ChevronDownIcon = ChevronDown;
export const ChevronLeft = bold(P.CaretLeftIcon);
export const ChevronRight = bold(P.CaretRightIcon);
export const ChevronRightIcon = ChevronRight;
export const ChevronUpIcon = bold(P.CaretUpIcon);
export const ChevronsLeft = bold(P.CaretDoubleLeftIcon);
export const ChevronsRight = bold(P.CaretDoubleRightIcon);
export const ChevronsUpDown = bold(P.CaretUpDownIcon);
export const EllipsisVertical = bold(P.DotsThreeVerticalIcon);
export const MoreHorizontal = bold(P.DotsThreeIcon);
export const LoaderCircle = bold(P.CircleNotchIcon);
export const Loader2Icon = LoaderCircle;
export const Minus = bold(P.MinusIcon);
export const Plus = bold(P.PlusIcon);
export const TextBold = bold(P.TextBIcon);
export const TextHeading = bold(P.TextHIcon);
export const X = bold(P.XIcon);
export const XIcon = X;
export const CircleIcon = preset(P.CircleIcon, 'fill');

// ---- the rest (duotone)

export const AlertCircle = duotone(P.WarningCircleIcon);
export const AlertTriangle = duotone(P.WarningIcon);
export const TriangleAlertIcon = AlertTriangle;
export const ArchiveRestore = duotone(P.BoxArrowUpIcon);
export const ArrowDownCircle = duotone(P.ArrowCircleDownIcon);
export const ArrowUpCircle = duotone(P.ArrowCircleUpIcon);
export const ArrowDownToLine = duotone(P.ArrowLineDownIcon);
export const ArrowUpFromLine = duotone(P.ArrowLineUpIcon);
export const Ban = duotone(P.ProhibitIcon);
export const Banknote = duotone(P.MoneyIcon);
export const BarChart3 = duotone(P.ChartBarIcon);
export const Bell = duotone(P.BellIcon);
export const BellOff = duotone(P.BellSlashIcon);
export const Boxes = duotone(P.WarehouseIcon);
export const Building2 = duotone(P.BuildingsIcon);
export const Calculator = duotone(P.CalculatorIcon);
export const CalendarClock = duotone(P.CalendarDotsIcon);
export const Camera = duotone(P.CameraIcon);
export const CheckCircle2 = duotone(P.CheckCircleIcon);
export const CircleCheck = CheckCircle2;
export const CircleCheckIcon = CheckCircle2;
export const CircleDollarSign = duotone(P.CurrencyCircleDollarIcon);
export const CirclePlus = duotone(P.PlusCircleIcon);
export const ClipboardCheck = duotone(P.ClipboardTextIcon);
export const Clock = duotone(P.ClockIcon);
export const Columns3 = duotone(P.ColumnsIcon);
export const Construction = duotone(P.TrafficConeIcon);
export const Copy = duotone(P.CopyIcon);
export const CreditCard = duotone(P.CreditCardIcon);
export const Download = duotone(P.DownloadSimpleIcon);
export const Eraser = duotone(P.EraserIcon);
export const ExternalLink = duotone(P.ArrowSquareOutIcon);
export const Eye = duotone(P.EyeIcon);
export const EyeOff = duotone(P.EyeSlashIcon);
export const FileCode = duotone(P.FileCodeIcon);
export const FileDown = duotone(P.FileArrowDownIcon);
export const FileKey2 = duotone(P.FileLockIcon);
export const FilePen = duotone(P.NotePencilIcon);
export const Signature = duotone(P.SignatureIcon);
export const FileQuestion = duotone(P.FileDashedIcon);
export const FileSpreadsheet = duotone(P.FileXlsIcon);
export const FileText = duotone(P.FileTextIcon);
export const FolderTree = duotone(P.TreeStructureIcon);
export const HandCoins = duotone(P.HandCoinsIcon);
export const Headset = duotone(P.HeadsetIcon);
export const History = duotone(P.ClockCounterClockwiseIcon);
export const ImageOff = duotone(P.ImageBrokenIcon);
export const ImagePlus = duotone(P.ImageSquareIcon);
export const Info = duotone(P.InfoIcon);
export const InfoIcon = Info;
export const KeyRound = duotone(P.KeyIcon);
export const Landmark = duotone(P.BankIcon);
export const LayoutDashboard = duotone(P.SquaresFourIcon);
export const LayoutList = duotone(P.ListBulletsIcon);
export const LifeBuoy = duotone(P.LifebuoyIcon);
export const Lock = duotone(P.LockIcon);
export const LogOut = duotone(P.SignOutIcon);
export const Mail = duotone(P.EnvelopeIcon);
export const MailCheck = duotone(P.EnvelopeOpenIcon);
export const MailPlus = duotone(P.UserPlusIcon);
export const MailX = duotone(P.EnvelopeSimpleIcon);
export const MapPin = duotone(P.MapPinIcon);
export const MessageCircle = duotone(P.WhatsappLogoIcon);
export const Monitor = duotone(P.MonitorIcon);
export const MonitorSmartphone = duotone(P.DevicesIcon);
export const Moon = duotone(P.MoonIcon);
export const OctagonXIcon = duotone(P.XCircleIcon);
export const XCircle = OctagonXIcon;
export const Package = duotone(P.PackageIcon);
export const PackageCheck = duotone(P.PackageIcon);
export const PackageMinus = duotone(P.StackMinusIcon);
export const PackageOpen = duotone(P.BoxArrowDownIcon);
export const PanelLeftIcon = duotone(P.SidebarSimpleIcon);
export const Paperclip = duotone(P.PaperclipIcon);
export const Pencil = duotone(P.PencilSimpleIcon);
export const Phone = duotone(P.PhoneIcon);
export const Play = duotone(P.PlayIcon);
export const Printer = duotone(P.PrinterIcon);
export const QrCode = duotone(P.QrCodeIcon);
export const Receipt = duotone(P.ReceiptIcon);
export const ReceiptText = duotone(P.InvoiceIcon);
export const RefreshCw = duotone(P.ArrowsClockwiseIcon);
export const RotateCw = duotone(P.ArrowClockwiseIcon);
export const Save = duotone(P.FloppyDiskIcon);
export const Search = duotone(P.MagnifyingGlassIcon);
export const SearchIcon = Search;
export const Send = duotone(P.PaperPlaneTiltIcon);
export const ServerCrash = duotone(P.CloudWarningIcon);
export const Settings = duotone(P.GearIcon);
export const ShieldAlert = duotone(P.ShieldWarningIcon);
export const ShieldCheck = duotone(P.ShieldCheckIcon);
export const ShieldOff = duotone(P.ShieldSlashIcon);
export const ShoppingBag = duotone(P.ShoppingBagIcon);
export const ShoppingCart = duotone(P.ShoppingCartIcon);
export const Smartphone = duotone(P.DeviceMobileIcon);
export const Star = duotone(P.StarIcon);
export const Store = duotone(P.StorefrontIcon);
export const Sun = duotone(P.SunIcon);
export const ThumbsUp = duotone(P.ThumbsUpIcon);
export const Ticket = duotone(P.TicketIcon);
export const Trash = duotone(P.TrashIcon);
export const Trash2 = Trash;
export const TrendingDown = duotone(P.TrendDownIcon);
export const TrendingUp = duotone(P.TrendUpIcon);
export const Undo2 = duotone(P.ArrowUUpLeftIcon);
export const Unlock = duotone(P.LockOpenIcon);
export const Upload = duotone(P.UploadSimpleIcon);
export const UserCircle = duotone(P.UserCircleIcon);
export const UserCog = duotone(P.UserGearIcon);
export const UserRound = duotone(P.UserIcon);
export const Users = duotone(P.UsersIcon);
export const Wallet = duotone(P.WalletIcon);
export const Wrench = duotone(P.WrenchIcon);
