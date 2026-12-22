export type CurrencyOption = {
  code: string;
  symbol: string;
  name: string;
};

export const POPULAR_CURRENCIES: CurrencyOption[] = [
  { code: "USD", symbol: "$", name: "US Dollar" },
  { code: "EUR", symbol: "€", name: "Euro" },
  { code: "GBP", symbol: "£", name: "British Pound" },
  { code: "CAD", symbol: "CA$", name: "Canadian Dollar" },
  { code: "AUD", symbol: "A$", name: "Australian Dollar" },
  { code: "NGN", symbol: "₦", name: "Nigerian Naira" },
  { code: "CHF", symbol: "CHF", name: "Swiss Franc" },
  { code: "JPY", symbol: "¥", name: "Japanese Yen" },
  { code: "INR", symbol: "₹", name: "Indian Rupee" },
  { code: "ZAR", symbol: "R", name: "South African Rand" },
  { code: "KES", symbol: "KSh", name: "Kenyan Shilling" },
  { code: "GHS", symbol: "₵", name: "Ghanaian Cedi" },
  { code: "SGD", symbol: "S$", name: "Singapore Dollar" },
  { code: "AED", symbol: "AED", name: "UAE Dirham" },
  { code: "BRL", symbol: "R$", name: "Brazilian Real" },
  { code: "MXN", symbol: "MX$", name: "Mexican Peso" },
  { code: "NZD", symbol: "NZ$", name: "New Zealand Dollar" },
  { code: "USDT", symbol: "₮", name: "Tether USD" }
];

const SYMBOLS: Record<string, string> = {
  USD: "$",
  EUR: "€",
  GBP: "£",
  NGN: "₦",
  CAD: "CA$",
  AUD: "A$",
  NZD: "NZ$",
  JPY: "¥",
  CNY: "¥",
  CHF: "CHF ",
  INR: "₹",
  ZAR: "R",
  KES: "KSh ",
  GHS: "₵",
  BRL: "R$",
  MXN: "MX$",
  SGD: "S$",
  HKD: "HK$",
  AED: "AED ",
  SAR: "SAR ",
  SEK: "kr ",
  NOK: "kr ",
  DKK: "kr ",
  PLN: "zł",
  TRY: "₺",
  KRW: "₩",
  USDT: "₮",
  USDC: "USDC "
};

export function currencySymbol(currencyCode = "USD"): string {
  const code = (currencyCode || "USD").toUpperCase();
  return SYMBOLS[code] ?? `${code} `;
}

export function formatCurrency(amount: number, currencyCode = "USD"): string {
  const code = (currencyCode || "USD").toUpperCase();
  const sign = amount < 0 ? "-" : "";
  const abs = Math.abs(amount);
  const formatted = abs.toLocaleString("en-US", {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2
  });
  return `${sign}${currencySymbol(code)}${formatted}`;
}

export function formatMinorUnits(minor: number, currencyCode = "USD"): string {
  return formatCurrency(minor / 100, currencyCode);
}
