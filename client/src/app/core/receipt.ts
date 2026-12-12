/**
 * Receipt photos and on-device scanning.
 * Text recognition runs inside the app with Tesseract (WebAssembly); the engine and English data ship with the
 * app under /ocr, so scanning is free, private and works offline. Nothing leaves the phone until the user saves.
 */
import { round2 } from './format';

export interface ScannedItem { name: string; amount: number; }
export interface ScannedReceipt {
  merchant: string | null;
  date: string | null; // yyyy-MM-dd
  total: number | null;
  subtotal: number | null;
  tax: number | null;
  tip: number | null;
  items: ScannedItem[];
  text: string;
}

/** Shrinks a photo to at most `maxSide` px and re-encodes it as JPEG (phone photos are often 4–8 MB). */
export async function compressImage(file: Blob, maxSide = 1800, quality = 0.82): Promise<Blob> {
  const bitmap = await loadImage(file);
  const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
  const canvas = document.createElement('canvas');
  canvas.width = Math.round(bitmap.width * scale);
  canvas.height = Math.round(bitmap.height * scale);
  const ctx = canvas.getContext('2d')!;
  ctx.fillStyle = '#fff';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
  if ('close' in bitmap) (bitmap as ImageBitmap).close();
  const blob = await new Promise<Blob | null>(resolve => canvas.toBlob(resolve, 'image/jpeg', quality));
  return blob ?? file;
}

async function loadImage(file: Blob): Promise<ImageBitmap | HTMLImageElement> {
  if ('createImageBitmap' in window) {
    try { return await createImageBitmap(file, { imageOrientation: 'from-image' }); } catch { /* fall back below */ }
  }
  const url = URL.createObjectURL(file);
  try {
    const img = new Image();
    img.src = url;
    await img.decode();
    return img;
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** Opens the camera (or the photo picker on desktop) and resolves with the chosen image, or null. */
export function pickImage(camera: boolean): Promise<File | null> {
  return new Promise(resolve => {
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = 'image/*';
    if (camera) input.setAttribute('capture', 'environment');
    input.onchange = () => resolve(input.files?.[0] ?? null);
    input.oncancel = () => resolve(null);
    input.click();
  });
}

/** Reads the text on a receipt photo. `onProgress` gets 0–1. */
export async function recognize(image: Blob, onProgress?: (p: number) => void): Promise<string> {
  const { createWorker } = await import('tesseract.js');
  const base = new URL('ocr/', document.baseURI).href;
  const worker = await createWorker('eng', 1, {
    workerPath: base + 'worker.min.js',
    corePath: base + 'core',
    langPath: base + 'lang',
    gzip: true,
    cacheMethod: 'none', // the data is bundled; no need for a second copy in IndexedDB
    logger: m => { if (m.status === 'recognizing text' && onProgress) onProgress(m.progress); },
  });
  try {
    // Larger, high-contrast text recognizes better; a phone photo of a receipt is usually fine as is.
    const prepared = await compressImage(image, 2200, 0.92);
    const { data } = await worker.recognize(prepared);
    return data.text;
  } finally {
    await worker.terminate();
  }
}

// ---------- parsing ----------

const TOTAL_WORDS = /\b(grand\s*total|total\s*(amount|due|payable)?|amount\s*(due|payable)|net\s*(amount|payable)|balance\s*due|to\s*pay)\b/i;
const SUBTOTAL_WORDS = /\b(sub\s*-?\s*total|subtotal|item\s*total|net\s*total)\b/i;
const TAX_WORDS = /\b(tax|vat|gst|cgst|sgst|igst|hst|pst|cess|service\s*tax)\b/i;
const TIP_WORDS = /\b(tip|gratuity|service\s*charge)\b/i;
const SKIP_WORDS = /\b(change|cash|card|visa|master|amex|upi|paid|tender|payment|rounding|round\s*off|discount\s*total|savings|balance|qty|quantity|items?\s*count|no\.?\s*of\s*items|invoice|bill\s*no|table|order|tel|phone|gstin|fssai|thank)\b/i;

// A price at the end of a line: 1,234.56 / 1.234,56 / 12.50 / ₹ 120 / $4.
const PRICE_AT_END = /(?:^|\s)[-–]?\s*(?:[₹$€£¥]|rs\.?|inr|usd|eur)?\s*(\d{1,3}(?:[,.]\d{3})*(?:[.,]\d{2})|\d+(?:[.,]\d{2})?)\s*[a-z]?\s*$/i;

function parseAmount(raw: string): number | null {
  let s = raw.replace(/\s/g, '');
  const lastSep = Math.max(s.lastIndexOf('.'), s.lastIndexOf(','));
  if (lastSep >= 0 && s.length - lastSep - 1 === 2) {
    s = s.slice(0, lastSep).replace(/[.,]/g, '') + '.' + s.slice(lastSep + 1);
  } else {
    s = s.replace(/[.,]/g, '');
  }
  const n = parseFloat(s);
  return Number.isFinite(n) ? round2(n) : null;
}

function priceOf(line: string): { amount: number; label: string } | null {
  const m = line.match(PRICE_AT_END);
  if (!m || m.index === undefined) return null;
  const amount = parseAmount(m[1]);
  if (amount === null || amount <= 0 || amount > 10_000_000) return null;
  return { amount, label: line.slice(0, m.index).trim() };
}

const MONTHS = ['jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'];

function findDate(text: string): string | null {
  const pad = (n: number) => String(n).padStart(2, '0');
  const ok = (y: number, m: number, d: number) => {
    if (y < 100) y += 2000;
    const date = new Date(y, m - 1, d);
    const now = new Date();
    if (date.getMonth() !== m - 1 || y < 2000 || date.getTime() > now.getTime() + 86_400_000) return null;
    return `${y}-${pad(m)}-${pad(d)}`;
  };
  // 2025-03-14
  let m = text.match(/\b(20\d{2})[-/.](\d{1,2})[-/.](\d{1,2})\b/);
  if (m) { const r = ok(+m[1], +m[2], +m[3]); if (r) return r; }
  // 14 Mar 2025 / Mar 14, 2025
  m = text.match(/\b(\d{1,2})[\s-]*([a-z]{3})[a-z]*[\s,-]*(\d{2,4})\b/i);
  if (m && MONTHS.includes(m[2].toLowerCase())) { const r = ok(+m[3], MONTHS.indexOf(m[2].toLowerCase()) + 1, +m[1]); if (r) return r; }
  m = text.match(/\b([a-z]{3})[a-z]*\s+(\d{1,2}),?\s+(\d{2,4})\b/i);
  if (m && MONTHS.includes(m[1].toLowerCase())) { const r = ok(+m[3], MONTHS.indexOf(m[1].toLowerCase()) + 1, +m[2]); if (r) return r; }
  // 14/03/2025 or 03/14/2025: prefer day-first unless that's impossible.
  m = text.match(/\b(\d{1,2})[/.-](\d{1,2})[/.-](\d{2,4})\b/);
  if (m) {
    const a = +m[1], b = +m[2], y = +m[3];
    return ok(y, b, a) ?? ok(y, a, b);
  }
  return null;
}

function cleanName(label: string): string {
  return label
    .replace(/^\d+\s*[x×@]\s*/i, '') // "2 x Coffee"
    .replace(/\s+\d+\s*[x×@]\s*[\d.,]+$/i, '') // "Coffee 2 x 3.50"
    .replace(/^[^a-z0-9]+|[^a-z0-9)]+$/gi, '')
    .replace(/\s{2,}/g, ' ')
    .slice(0, 100)
    .trim();
}

export function parseReceipt(text: string): ScannedReceipt {
  const lines = text.split(/\r?\n/).map(l => l.replace(/[|]/g, ' ').trim()).filter(l => l.length > 1);
  const result: ScannedReceipt = { merchant: null, date: findDate(text), total: null, subtotal: null, tax: null, tip: null, items: [], text };

  // The merchant is usually the first line with real letters in it.
  result.merchant = lines.find(l => /[a-z]{3,}/i.test(l) && !priceOf(l) && !/\d{5,}/.test(l))?.replace(/\s{2,}/g, ' ').slice(0, 60) ?? null;

  let taxSum = 0;
  let totalLineIndex = -1;
  lines.forEach((line, i) => {
    const p = priceOf(line);
    if (!p) return;
    if (SUBTOTAL_WORDS.test(line)) { result.subtotal = p.amount; return; }
    if (TOTAL_WORDS.test(line)) {
      // Keep the largest "total" (some receipts print totals before tax, then the grand total).
      if (result.total === null || p.amount >= result.total) { result.total = p.amount; totalLineIndex = i; }
      return;
    }
    if (TIP_WORDS.test(line)) { result.tip = round2((result.tip ?? 0) + p.amount); return; }
    if (TAX_WORDS.test(line)) {
      if (!/%\s*$/.test(p.label) || p.amount < 100) taxSum = round2(taxSum + p.amount);
      return;
    }
    if (SKIP_WORDS.test(line)) return;
    if (totalLineIndex >= 0) return; // lines after the total are payment details
    const name = cleanName(p.label);
    if (name.length < 2 || !/[a-z]/i.test(name)) return;
    result.items.push({ name, amount: p.amount });
  });
  if (taxSum > 0) result.tax = taxSum;

  const itemsSum = round2(result.items.reduce((s, i) => s + i.amount, 0));
  if (result.total === null) {
    const extras = (result.tax ?? 0) + (result.tip ?? 0);
    result.total = result.subtotal !== null ? round2(result.subtotal + extras) : itemsSum > 0 ? round2(itemsSum + extras) : null;
  }
  // If the items clearly don't belong to the total (OCR noise), drop the ones that make it impossible.
  if (result.total !== null && itemsSum > result.total * 1.05) {
    result.items = result.items.filter(i => i.amount < result.total!);
  }
  return result;
}

// ---------- automatic categories (beyond what most apps do: no need to pick one by hand) ----------

const CATEGORY_HINTS: [RegExp, string][] = [
  [/\b(uber|ola|lyft|taxi|cab|rapido|bolt|grab)\b/i, 'taxi'],
  [/\b(petrol|diesel|fuel|gas station|shell|bpcl|hpcl|indian oil|chevron|exxon)\b/i, 'fuel'],
  [/\b(flight|airline|airways|indigo|vistara|air india|emirates|ryanair|easyjet|airport)\b/i, 'plane'],
  [/\b(train|metro|irctc|rail|bus|subway)\b/i, 'bus-train'],
  [/\b(hotel|inn|resort|hostel|airbnb|oyo|booking\.com|lodge|stay)\b/i, 'hotel'],
  [/\b(parking|toll)\b/i, 'parking'],
  [/\b(grocer|supermarket|mart|bigbasket|blinkit|zepto|instamart|dmart|walmart|tesco|aldi|lidl|costco|kroger|vegetables|fruits)\b/i, 'groceries'],
  [/\b(restaurant|cafe|café|coffee|starbucks|pizza|burger|kfc|mcdonald|domino|swiggy|zomato|dinner|lunch|breakfast|brunch|bistro|bar & grill|biryani|dhaba|bakery|food)\b/i, 'dining'],
  [/\b(beer|wine|liquor|pub|brewery|bar)\b/i, 'liquor'],
  [/\b(movie|cinema|pvr|inox|netflix|imax|theatre)\b/i, 'movies'],
  [/\b(spotify|concert|music)\b/i, 'music'],
  [/\b(rent)\b/i, 'rent'],
  [/\b(electricity|power bill|bescom|tneb|electric)\b/i, 'electricity'],
  [/\b(water bill|water)\b/i, 'water'],
  [/\b(wifi|internet|broadband|airtel|jio|vodafone|vi |phone bill|mobile recharge|recharge|dth)\b/i, 'tv-phone-internet'],
  [/\b(pharmacy|chemist|apollo|medplus|hospital|clinic|doctor|medicine|medical)\b/i, 'medical'],
  [/\b(amazon|flipkart|electronics|croma|reliance digital|best buy)\b/i, 'electronics'],
  [/\b(clothes|clothing|zara|h&m|myntra|uniqlo|shoes)\b/i, 'clothing'],
  [/\b(gift|birthday)\b/i, 'gifts'],
  [/\b(gym|cricket|football|badminton|sports|turf)\b/i, 'sports'],
  [/\b(cleaning|maid|laundry)\b/i, 'cleaning'],
  [/\b(insurance)\b/i, 'insurance'],
  [/\b(school|tuition|course|books|udemy)\b/i, 'education'],
];

/** Suggests a category from a description or merchant name, or null if nothing matches. */
export function guessCategory(text: string): string | null {
  for (const [re, key] of CATEGORY_HINTS) if (re.test(text)) return key;
  return null;
}
