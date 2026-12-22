"use client";

import { createContext, useCallback, useContext, useEffect, useState } from "react";
import { api } from "@/lib/api";

type CurrencyContextValue = {
  baseCurrency: string;
  setBaseCurrency: (code: string) => void;
  refreshCurrency: () => Promise<void>;
};

const CurrencyContext = createContext<CurrencyContextValue>({
  baseCurrency: "USD",
  setBaseCurrency: () => {},
  refreshCurrency: async () => {}
});

export function CurrencyProvider({ children }: { children: React.ReactNode }) {
  const [baseCurrency, setBaseCurrencyState] = useState("USD");

  const setBaseCurrency = useCallback((code: string) => {
    const clean = (code || "USD").trim().toUpperCase();
    setBaseCurrencyState(clean);
    if (typeof window !== "undefined") {
      try {
        window.localStorage.setItem("financeos:baseCurrency", clean);
      } catch {
        // ignore storage restrictions
      }
    }
  }, []);

  const refreshCurrency = useCallback(async () => {
    try {
      const me = await api.me();
      if (me.authenticated && me.baseCurrency) {
        setBaseCurrency(me.baseCurrency);
      }
    } catch {
      // unauthenticated or offline
    }
  }, [setBaseCurrency]);

  useEffect(() => {
    if (typeof window !== "undefined") {
      try {
        const cached = window.localStorage.getItem("financeos:baseCurrency");
        if (cached) setBaseCurrencyState(cached);
      } catch {
        // ignore
      }
    }
    void refreshCurrency();
  }, [refreshCurrency]);

  return (
    <CurrencyContext.Provider value={{ baseCurrency, setBaseCurrency, refreshCurrency }}>
      {children}
    </CurrencyContext.Provider>
  );
}

export function useBaseCurrency() {
  return useContext(CurrencyContext);
}
