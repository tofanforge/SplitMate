import { CurrencyAmount, GroupType } from './models';

const formatters = new Map<string, Intl.NumberFormat>();

export function money(amount: number, currency: string): string {
  let f = formatters.get(currency);
  if (!f) {
    try {
      f = new Intl.NumberFormat(undefined, { style: 'currency', currency, minimumFractionDigits: 2, maximumFractionDigits: 2 });
    } catch {
      f = new Intl.NumberFormat(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    }
    formatters.set(currency, f);
  }
  return f.format(Math.abs(amount));
}

export function moneyList(items: CurrencyAmount[]): string {
  return items.map(i => money(i.amount, i.currency)).join(' + ');
}

export function round2(n: number): number {
  return Math.round((n + Number.EPSILON) * 100) / 100;
}

export function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  return ((parts[0]?.[0] ?? '?') + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}

const AVATAR_COLORS = ['#1aa37a', '#e8632b', '#5b6ee1', '#c0399e', '#0f8bb5', '#b8860b', '#7d55c7', '#d94848', '#2e8b57', '#8a6d3b'];
export function avatarColor(id: string): string {
  let h = 0;
  for (const c of id) h = (h * 31 + c.charCodeAt(0)) | 0;
  return AVATAR_COLORS[Math.abs(h) % AVATAR_COLORS.length];
}

export function monthKey(date: string): string {
  return new Date(date).toLocaleDateString(undefined, { month: 'long', year: 'numeric' });
}

export function shortDate(date: string): { month: string; day: string } {
  const d = new Date(date);
  return { month: d.toLocaleDateString(undefined, { month: 'short' }), day: String(d.getDate()) };
}

export function timeAgo(date: string): string {
  const seconds = Math.round((Date.now() - new Date(date).getTime()) / 1000);
  if (seconds < 60) return 'just now';
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  if (hours < 24) return `${hours} hr ago`;
  const days = Math.round(hours / 24);
  if (days < 7) return `${days} day${days === 1 ? '' : 's'} ago`;
  return new Date(date).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' });
}

export function toDateInput(date: string | Date): string {
  const d = new Date(date);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

/** Converts a yyyy-MM-dd input value to an ISO timestamp at local noon (avoids timezone day shifts). */
export function fromDateInput(value: string): string {
  const [y, m, d] = value.split('-').map(Number);
  return new Date(y, m - 1, d, 12, 0, 0).toISOString();
}

export const GROUP_TYPES: { value: GroupType; label: string; icon: string }[] = [
  { value: 'Home', label: 'Home', icon: 'home-outline' },
  { value: 'Trip', label: 'Trip', icon: 'airplane-outline' },
  { value: 'Couple', label: 'Couple', icon: 'heart-outline' },
  { value: 'Other', label: 'Other', icon: 'list-outline' },
];

export function groupIcon(type: GroupType): string {
  return GROUP_TYPES.find(t => t.value === type)?.icon ?? 'people-outline';
}

export interface CategoryInfo { key: string; label: string; group: string; icon: string; color: string; }

const C = (group: string, color: string, icon: string, items: [string, string, string?][]): CategoryInfo[] =>
  items.map(([key, label, i]) => ({ key, label, group, icon: i ?? icon, color }));

export const CATEGORIES: CategoryInfo[] = [
  { key: 'general', label: 'General', group: 'Uncategorized', icon: 'receipt-outline', color: '#8a8f98' },
  ...C('Food and drink', '#2e9e6a', 'restaurant-outline', [
    ['dining', 'Dining out'], ['groceries', 'Groceries', 'cart-outline'], ['liquor', 'Liquor', 'wine-outline'], ['food-other', 'Other'],
  ]),
  ...C('Entertainment', '#7d55c7', 'film-outline', [
    ['movies', 'Movies'], ['games', 'Games', 'game-controller-outline'], ['music', 'Music', 'musical-notes-outline'],
    ['sports', 'Sports', 'football-outline'], ['entertainment-other', 'Other', 'ticket-outline'],
  ]),
  ...C('Home', '#0f8bb5', 'home-outline', [
    ['rent', 'Rent'], ['mortgage', 'Mortgage'], ['electronics', 'Electronics', 'laptop-outline'], ['furniture', 'Furniture', 'bed-outline'],
    ['household', 'Household supplies', 'basket-outline'], ['maintenance', 'Maintenance', 'hammer-outline'], ['pets', 'Pets', 'paw-outline'],
    ['services', 'Services', 'construct-outline'], ['home-other', 'Other'],
  ]),
  ...C('Life', '#c0399e', 'heart-outline', [
    ['childcare', 'Childcare', 'happy-outline'], ['clothing', 'Clothing', 'shirt-outline'], ['education', 'Education', 'school-outline'],
    ['gifts', 'Gifts', 'gift-outline'], ['insurance', 'Insurance', 'shield-checkmark-outline'], ['medical', 'Medical expenses', 'medkit-outline'],
    ['taxes', 'Taxes', 'document-text-outline'], ['life-other', 'Other'],
  ]),
  ...C('Transportation', '#e8632b', 'car-outline', [
    ['bus-train', 'Bus/train', 'train-outline'], ['car', 'Car'], ['fuel', 'Gas/fuel', 'speedometer-outline'], ['hotel', 'Hotel', 'bed-outline'],
    ['parking', 'Parking', 'navigate-outline'], ['plane', 'Plane', 'airplane-outline'], ['taxi', 'Taxi'], ['transport-other', 'Other', 'bicycle-outline'],
  ]),
  ...C('Utilities', '#b8860b', 'flash-outline', [
    ['electricity', 'Electricity'], ['heat-gas', 'Heat/gas', 'flame-outline'], ['cleaning', 'Cleaning', 'sparkles-outline'],
    ['trash', 'Trash', 'trash-bin-outline'], ['tv-phone-internet', 'TV/Phone/Internet', 'wifi-outline'], ['water', 'Water', 'water-outline'],
    ['utilities-other', 'Other'],
  ]),
];

export function category(key: string): CategoryInfo {
  return CATEGORIES.find(c => c.key === key) ?? CATEGORIES[0];
}

export const CURRENCIES = [
  'USD', 'EUR', 'GBP', 'INR', 'AUD', 'CAD', 'JPY', 'CNY', 'SGD', 'AED', 'CHF', 'NZD', 'ZAR', 'BRL', 'MXN', 'SEK', 'NOK',
  'DKK', 'HKD', 'KRW', 'THB', 'MYR', 'IDR', 'PHP', 'PKR', 'BDT', 'LKR', 'NPR', 'SAR', 'QAR', 'KWD', 'TRY', 'PLN', 'CZK',
  'HUF', 'ILS', 'EGP', 'NGN', 'KES', 'RUB', 'ARS', 'CLP', 'COP', 'PEN', 'VND', 'TWD',
];

export const REPEAT_OPTIONS = [
  { value: 'None', label: 'Never' }, { value: 'Daily', label: 'Daily' }, { value: 'Weekly', label: 'Weekly' },
  { value: 'Fortnightly', label: 'Every 2 weeks' }, { value: 'Monthly', label: 'Monthly' }, { value: 'Yearly', label: 'Yearly' },
] as const;
