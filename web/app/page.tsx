"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { Shell, Card, MoneyView, ExplainModal } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { SpendingVelocityWidget } from "@/components/spending-velocity";
import { OfflineIndicator } from "@/components/offline-indicator";
import { AskLedger } from "@/components/ask-ledger";
import { api } from "@/lib/api";
import type { Dashboard } from "@/lib/types";

export default function HomePage() {
  const { setBaseCurrency } = useBaseCurrency();
  const [data, setData] = useState<Dashboard | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [metric, setMetric] = useState<string | null>(null);

  useEffect(() => {
    void api.dashboard()
      .then((res) => {
        setData(res);
        if (res.baseCurrency) setBaseCurrency(res.baseCurrency);
      })
      .catch((err: Error) => setError(err.message));
  }, [setBaseCurrency]);

  if (error) return <Shell><p className="error">{error}</p></Shell>;
  if (!data) return <Shell><p className="lede">Loading your financial position…</p></Shell>;

  return (
    <Shell>
      <h1>How am I doing financially?</h1>
      <p className="lede">Confirmed net worth, spendable cash, and the jobs your money already has ({data.baseCurrency}).</p>

      <OfflineIndicator />

      {data.unknowns.length > 0 && (
        <Card title="Still to enter">
          <ul style={{ listStyle: "none", padding: 0, margin: 0 }}>{data.unknowns.map((item) => (
            <li key={item.href + item.text}><Link className="action-link" href={item.href}>{item.text}</Link></li>
          ))}</ul>
        </Card>
      )}

      <div style={{ marginTop: 16 }}>
        <SpendingVelocityWidget />
      </div>

      <div className="grid four" style={{ marginTop: 16 }}>
        <button className="card map-node" onClick={() => setMetric("net-worth")}>
          <h2>Confirmed net worth</h2>
          <MoneyView money={data.netWorth} large />
        </button>
        <button className="card map-node" onClick={() => setMetric("spendable")}>
          <h2>Actually spendable</h2>
          <MoneyView money={data.spendable} large />
          <p className="sentence" style={{ marginTop: 8 }}>{data.spendableSentence}</p>
        </button>
        <Card title="Emergency">
          <MoneyView money={data.emergencyFund} />
          <p className="sentence" style={{ marginTop: 8 }}>{data.emergencySentence}</p>
        </Card>
        <button className="card map-node" onClick={() => setMetric("housing-gap")}>
          <h2>Housing</h2>
          <MoneyView money={data.housingFund} />
          <p className="sentence" style={{ marginTop: 8 }}>{data.housingSentence}</p>
        </button>
      </div>

      <div className="grid four" style={{ marginTop: 16 }}>
        <Card title="This month income"><MoneyView money={data.thisMonth.income} /></Card>
        <Card title="Personal spending"><MoneyView money={data.thisMonth.expenses} /></Card>
        <Card title="Savings recorded"><MoneyView money={data.thisMonth.savings} /></Card>
        <Card title="Family support"><MoneyView money={data.thisMonth.familySupport} /></Card>
      </div>

      <div className="grid two" style={{ marginTop: 16 }}>
        <Card title="Action required">
          <p style={{ margin: "0 0 8px" }}><Link className="action-link" href="/today">Open today&apos;s financial actions</Link></p>
          <ul>{data.actionRequired.map((item) => <li key={item}>{item}</li>)}</ul>
        </Card>
        <Card title="This month, in words">
          <p className="sentence">{data.savingsRateSentence}</p>
          <p className="sentence">
            Career/business: {data.thisMonth.careerBusiness.formatted}.
            {data.thisMonth.betting && (data.thisMonth.betting.minor ?? 0) > 0 ? ` Betting: ${data.thisMonth.betting.formatted}.` : ""}
            {" "}Transfers: {data.thisMonth.transfers.formatted} — movements of capital, not expenses.
          </p>
        </Card>
      </div>

      <div style={{ marginTop: 16 }}>
        <AskLedger />
      </div>

      {metric && <ExplainModal metric={metric} onClose={() => setMetric(null)} />}
    </Shell>
  );
}
