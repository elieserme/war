/**
 * The icons of the app: Phosphor (@phosphor-icons/react), under the names the screens use.
 *
 * - duotone (the default): the icons that stand out, in the menu, titles, cards, empty states and
 *   buttons with a label; the second tone is the current color at 20%, so it follows the theme.
 * - bold: the small controls (arrows, carets, check, plus, minus, close, more, the spinner), where
 *   the duotone fill blurs at 16px; bold is about the stroke of the old lucide icons.
 * - fill: the dot of a radio or a menu item.
 *
 * A screen may pass weight only to the icons declared here with another weight (<Star weight="fill" />). Every icon is 24px unless a
 * class sizes it, as lucide was (the buttons size their svg to 16px).
 */
import { forwardRef, type ForwardRefExoticComponent, type RefAttributes } from 'react';
import * as P from '@phosphor-icons/react';
import type { Icon, IconProps, IconWeight } from '@phosphor-icons/react';

/**
 * An icon in its weight. The build leaves in each icon only the weights this file names
 * (vite-icon-weights.ts), so an icon takes the weight prop only for the other weights it was
 * declared with here: duotone(P.StarIcon, 'fill') is what lets a screen write <Star weight="fill" />.
 */
export type PresetIcon<Other extends IconWeight = never> = ForwardRefExoticComponent<
  Omit<IconProps, 'weight'> & { weight?: Other } & RefAttributes<SVGSVGElement>
>;
export type IconComponent = PresetIcon;
export type { IconProps, IconWeight };

function preset<Other extends IconWeight = never>(Base: Icon, weight: IconWeight, ..._others: Other[]): PresetIcon<Other> {
  const Preset = forwardRef<SVGSVGElement, Omit<IconProps, 'weight'> & { weight?: Other }>((props, ref) => (
    <Base ref={ref} {...props} size={props.size ?? 24} weight={props.weight ?? weight} />
  ));
  Preset.displayName = Base.displayName;
  return Preset;
}
const duotone = <Other extends IconWeight = never>(Base: Icon, ...others: Other[]) => /*#__PURE__*/ preset(Base, 'duotone', ...others);
const bold = <Other extends IconWeight = never>(Base: Icon, ...others: Other[]) => /*#__PURE__*/ preset(Base, 'bold', ...others);

// ---- the controls (bold)

export const ArrowDown = /*#__PURE__*/ bold(P.ArrowDownIcon);
export const ArrowDownLeft = /*#__PURE__*/ bold(P.ArrowDownLeftIcon);
export const ArrowLeft = /*#__PURE__*/ bold(P.ArrowLeftIcon);
export const ArrowRight = /*#__PURE__*/ bold(P.ArrowRightIcon);
export const ArrowUp = /*#__PURE__*/ bold(P.ArrowUpIcon);
export const ArrowUpRight = /*#__PURE__*/ bold(P.ArrowUpRightIcon);
export const Check = /*#__PURE__*/ bold(P.CheckIcon);
export const CheckIcon = Check;
export const CheckCheck = /*#__PURE__*/ bold(P.ChecksIcon);
export const ChevronDown = /*#__PURE__*/ bold(P.CaretDownIcon);
export const ChevronDownIcon = ChevronDown;
export const ChevronLeft = /*#__PURE__*/ bold(P.CaretLeftIcon);
export const ChevronRight = /*#__PURE__*/ bold(P.CaretRightIcon);
export const ChevronRightIcon = ChevronRight;
export const ChevronUpIcon = /*#__PURE__*/ bold(P.CaretUpIcon);
export const ChevronsLeft = /*#__PURE__*/ bold(P.CaretDoubleLeftIcon);
export const ChevronsRight = /*#__PURE__*/ bold(P.CaretDoubleRightIcon);
export const ChevronsUpDown = /*#__PURE__*/ bold(P.CaretUpDownIcon);
export const EllipsisVertical = /*#__PURE__*/ bold(P.DotsThreeVerticalIcon);
export const MoreHorizontal = /*#__PURE__*/ bold(P.DotsThreeIcon);
export const LoaderCircle = /*#__PURE__*/ bold(P.CircleNotchIcon);
export const Loader2Icon = LoaderCircle;
export const Minus = /*#__PURE__*/ bold(P.MinusIcon);
export const Plus = /*#__PURE__*/ bold(P.PlusIcon);
export const TextBold = /*#__PURE__*/ bold(P.TextBIcon);
export const TextHeading = /*#__PURE__*/ bold(P.TextHIcon);
export const X = /*#__PURE__*/ bold(P.XIcon);
export const XIcon = X;
export const CircleIcon = /*#__PURE__*/ preset(P.CircleIcon, 'fill');

// ---- the rest (duotone)

export const AlertCircle = /*#__PURE__*/ duotone(P.WarningCircleIcon);
export const AlertTriangle = /*#__PURE__*/ duotone(P.WarningIcon);
export const TriangleAlertIcon = AlertTriangle;
export const ArchiveRestore = /*#__PURE__*/ duotone(P.BoxArrowUpIcon);
export const ArrowDownCircle = /*#__PURE__*/ duotone(P.ArrowCircleDownIcon);
export const ArrowUpCircle = /*#__PURE__*/ duotone(P.ArrowCircleUpIcon);
export const ArrowDownToLine = /*#__PURE__*/ duotone(P.ArrowLineDownIcon);
export const ArrowUpFromLine = /*#__PURE__*/ duotone(P.ArrowLineUpIcon);
export const Ban = /*#__PURE__*/ duotone(P.ProhibitIcon);
export const Banknote = /*#__PURE__*/ duotone(P.MoneyIcon);
export const BarChart3 = /*#__PURE__*/ duotone(P.ChartBarIcon);
export const Bell = /*#__PURE__*/ duotone(P.BellIcon);
export const BellOff = /*#__PURE__*/ duotone(P.BellSlashIcon);
export const Boxes = /*#__PURE__*/ duotone(P.WarehouseIcon);
export const Building2 = /*#__PURE__*/ duotone(P.BuildingsIcon);
export const Calculator = /*#__PURE__*/ duotone(P.CalculatorIcon);
export const CalendarClock = /*#__PURE__*/ duotone(P.CalendarDotsIcon);
export const Camera = /*#__PURE__*/ duotone(P.CameraIcon);
export const CheckCircle2 = /*#__PURE__*/ duotone(P.CheckCircleIcon);
export const CircleCheck = CheckCircle2;
export const CircleCheckIcon = CheckCircle2;
export const CircleDollarSign = /*#__PURE__*/ duotone(P.CurrencyCircleDollarIcon);
export const CirclePlus = /*#__PURE__*/ duotone(P.PlusCircleIcon);
export const ClipboardCheck = /*#__PURE__*/ duotone(P.ClipboardTextIcon);
export const Clock = /*#__PURE__*/ duotone(P.ClockIcon);
export const Columns3 = /*#__PURE__*/ duotone(P.ColumnsIcon);
export const Construction = /*#__PURE__*/ duotone(P.TrafficConeIcon);
export const Copy = /*#__PURE__*/ duotone(P.CopyIcon);
export const CreditCard = /*#__PURE__*/ duotone(P.CreditCardIcon);
export const Download = /*#__PURE__*/ duotone(P.DownloadSimpleIcon);
export const Eraser = /*#__PURE__*/ duotone(P.EraserIcon);
export const ExternalLink = /*#__PURE__*/ duotone(P.ArrowSquareOutIcon);
export const Eye = /*#__PURE__*/ duotone(P.EyeIcon);
export const EyeOff = /*#__PURE__*/ duotone(P.EyeSlashIcon);
export const FileCode = /*#__PURE__*/ duotone(P.FileCodeIcon);
export const FileDown = /*#__PURE__*/ duotone(P.FileArrowDownIcon);
export const FileKey2 = /*#__PURE__*/ duotone(P.FileLockIcon);
export const FilePen = /*#__PURE__*/ duotone(P.NotePencilIcon);
export const Signature = /*#__PURE__*/ duotone(P.SignatureIcon);
export const FileQuestion = /*#__PURE__*/ duotone(P.FileDashedIcon);
export const FileSpreadsheet = /*#__PURE__*/ duotone(P.FileXlsIcon);
export const FileText = /*#__PURE__*/ duotone(P.FileTextIcon);
export const FolderTree = /*#__PURE__*/ duotone(P.TreeStructureIcon);
export const HandCoins = /*#__PURE__*/ duotone(P.HandCoinsIcon);
export const Headset = /*#__PURE__*/ duotone(P.HeadsetIcon);
export const History = /*#__PURE__*/ duotone(P.ClockCounterClockwiseIcon);
export const ImageOff = /*#__PURE__*/ duotone(P.ImageBrokenIcon);
export const ImagePlus = /*#__PURE__*/ duotone(P.ImageSquareIcon);
export const Info = /*#__PURE__*/ duotone(P.InfoIcon);
export const InfoIcon = Info;
export const KeyRound = /*#__PURE__*/ duotone(P.KeyIcon);
export const Landmark = /*#__PURE__*/ duotone(P.BankIcon);
export const LayoutDashboard = /*#__PURE__*/ duotone(P.SquaresFourIcon);
export const LayoutList = /*#__PURE__*/ duotone(P.ListBulletsIcon);
export const LifeBuoy = /*#__PURE__*/ duotone(P.LifebuoyIcon);
export const LinkBreak = /*#__PURE__*/ duotone(P.LinkBreakIcon);
export const LinkSimple = /*#__PURE__*/ duotone(P.LinkSimpleIcon);
export const Lock = /*#__PURE__*/ duotone(P.LockIcon);
export const LogOut = /*#__PURE__*/ duotone(P.SignOutIcon);
export const Mail = /*#__PURE__*/ duotone(P.EnvelopeIcon);
export const MailCheck = /*#__PURE__*/ duotone(P.EnvelopeOpenIcon);
export const MailPlus = /*#__PURE__*/ duotone(P.UserPlusIcon);
export const MailX = /*#__PURE__*/ duotone(P.EnvelopeSimpleIcon);
export const MapPin = /*#__PURE__*/ duotone(P.MapPinIcon);
export const MessageCircle = /*#__PURE__*/ duotone(P.WhatsappLogoIcon);
export const Monitor = /*#__PURE__*/ duotone(P.MonitorIcon);
export const MonitorSmartphone = /*#__PURE__*/ duotone(P.DevicesIcon);
export const Moon = /*#__PURE__*/ duotone(P.MoonIcon, 'regular');
export const OctagonXIcon = /*#__PURE__*/ duotone(P.XCircleIcon);
export const XCircle = OctagonXIcon;
export const Package = /*#__PURE__*/ duotone(P.PackageIcon);
export const PackageCheck = /*#__PURE__*/ duotone(P.PackageIcon);
export const PackageMinus = /*#__PURE__*/ duotone(P.StackMinusIcon);
export const PackageOpen = /*#__PURE__*/ duotone(P.BoxArrowDownIcon);
export const PanelLeftIcon = /*#__PURE__*/ duotone(P.SidebarSimpleIcon);
export const Paperclip = /*#__PURE__*/ duotone(P.PaperclipIcon);
export const Pencil = /*#__PURE__*/ duotone(P.PencilSimpleIcon);
export const Phone = /*#__PURE__*/ duotone(P.PhoneIcon);
export const Play = /*#__PURE__*/ duotone(P.PlayIcon);
export const Printer = /*#__PURE__*/ duotone(P.PrinterIcon);
export const QrCode = /*#__PURE__*/ duotone(P.QrCodeIcon);
export const Receipt = /*#__PURE__*/ duotone(P.ReceiptIcon);
export const ReceiptText = /*#__PURE__*/ duotone(P.InvoiceIcon);
export const RefreshCw = /*#__PURE__*/ duotone(P.ArrowsClockwiseIcon);
export const RotateCw = /*#__PURE__*/ duotone(P.ArrowClockwiseIcon);
export const Save = /*#__PURE__*/ duotone(P.FloppyDiskIcon);
export const Search = /*#__PURE__*/ duotone(P.MagnifyingGlassIcon);
export const SearchIcon = Search;
export const Send = /*#__PURE__*/ duotone(P.PaperPlaneTiltIcon);
export const ServerCrash = /*#__PURE__*/ duotone(P.CloudWarningIcon);
export const Settings = /*#__PURE__*/ duotone(P.GearIcon);
export const ShieldAlert = /*#__PURE__*/ duotone(P.ShieldWarningIcon);
export const ShieldCheck = /*#__PURE__*/ duotone(P.ShieldCheckIcon);
export const ShieldOff = /*#__PURE__*/ duotone(P.ShieldSlashIcon);
export const ShoppingBag = /*#__PURE__*/ duotone(P.ShoppingBagIcon);
export const ShoppingCart = /*#__PURE__*/ duotone(P.ShoppingCartIcon);
export const Smartphone = /*#__PURE__*/ duotone(P.DeviceMobileIcon);
export const Star = /*#__PURE__*/ duotone(P.StarIcon, 'fill');
export const Store = /*#__PURE__*/ duotone(P.StorefrontIcon);
export const Sun = /*#__PURE__*/ duotone(P.SunIcon, 'regular');
export const ThumbsUp = /*#__PURE__*/ duotone(P.ThumbsUpIcon);
export const Ticket = /*#__PURE__*/ duotone(P.TicketIcon);
export const Trash = /*#__PURE__*/ duotone(P.TrashIcon);
export const Trash2 = Trash;
export const TrendingDown = /*#__PURE__*/ duotone(P.TrendDownIcon);
export const TrendingUp = /*#__PURE__*/ duotone(P.TrendUpIcon);
export const Undo2 = /*#__PURE__*/ duotone(P.ArrowUUpLeftIcon);
export const Unlock = /*#__PURE__*/ duotone(P.LockOpenIcon);
export const Upload = /*#__PURE__*/ duotone(P.UploadSimpleIcon);
export const UserCircle = /*#__PURE__*/ duotone(P.UserCircleIcon);
export const UserCog = /*#__PURE__*/ duotone(P.UserGearIcon);
export const UserRound = /*#__PURE__*/ duotone(P.UserIcon);
export const Users = /*#__PURE__*/ duotone(P.UsersIcon);
export const Wallet = /*#__PURE__*/ duotone(P.WalletIcon);
export const Wrench = /*#__PURE__*/ duotone(P.WrenchIcon);
