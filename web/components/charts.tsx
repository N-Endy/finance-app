"use client";

import { useId, useState } from "react";
import { Card } from "@/components/ui";
import { useBaseCurrency } from "@/components/currency-context";
import { formatCurrency } from "@/lib/currency";

export function NetWorthTrajectoryChart({
  currentNetWorth,
  monthlySavings,
  annualReturnRate = 0.08,
  currencyCode
}: {
  currentNetWorth: number;
  monthlySavings?: number;
  annualReturnRate?: number;
  currencyCode?: string;
}) {
  const { baseCurrency } = useBaseCurrency();
  const ccy = currencyCode ?? baseCurrency;
  const effectiveMonthlySavings = monthlySavings ?? (currentNetWorth > 0 ? Math.round(currentNetWorth * 0.03) : 500);

  const gradientId = useId();
  const [hoveredMonth, setHoveredMonth] = useState<number | null>(null);

  const points: { month: string; netWorth: number }[] = [];
  const monthNames = ["Now", "+1m", "+2m", "+3m", "+4m", "+5m", "+6m", "+7m", "+8m", "+9m", "+10m", "+11m", "+12m"];
  const monthlyRate = annualReturnRate / 12;

  let balance = Math.max(0, currentNetWorth);
  for (let i = 0; i <= 12; i++) {
    points.push({ month: monthNames[i], netWorth: Math.round(balance) });
    balance = balance * (1 + monthlyRate) + effectiveMonthlySavings;
  }

  const minVal = points[0].netWorth * 0.95;
  const maxVal = points[points.length - 1].netWorth * 1.05;
  const range = maxVal - minVal || 1;

  const width = 600;
  const height = 200;
  const padding = 30;

  const getX = (idx: number) => padding + (idx / (points.length - 1)) * (width - 2 * padding);
  const getY = (val: number) => height - padding - ((val - minVal) / range) * (height - 2 * padding);

  const pathD = points.reduce((acc, pt, idx) => {
    const x = getX(idx);
    const y = getY(pt.netWorth);
    return idx === 0 ? `M ${x},${y}` : `${acc} L ${x},${y}`;
  }, "");

  const areaD = `${pathD} L ${getX(points.length - 1)},${height - padding} L ${getX(0)},${height - padding} Z`;

  return (
    <Card title="12-Month Net Worth Trajectory">
      <p className="sentence">
        Illustrative projection compounding at {(annualReturnRate * 100).toFixed(0)}% p.a. with {formatCurrency(effectiveMonthlySavings, ccy)}/mo contributions.
      </p>

      <div style={{ position: "relative", width: "100%", overflowX: "auto" }}>
        <svg viewBox={`0 0 ${width} ${height}`} style={{ width: "100%", height: "auto", display: "block" }}>
          <defs>
            <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
              <stop offset="0%" stopColor="#1ee087" stopOpacity="0.3" />
              <stop offset="100%" stopColor="#1ee087" stopOpacity="0.0" />
            </linearGradient>
          </defs>

          <line x1={padding} y1={padding} x2={width - padding} y2={padding} stroke="rgba(255,255,255,0.06)" strokeDasharray="3 3" />
          <line x1={padding} y1={height / 2} x2={width - padding} y2={height / 2} stroke="rgba(255,255,255,0.06)" strokeDasharray="3 3" />
          <line x1={padding} y1={height - padding} x2={width - padding} y2={height - padding} stroke="rgba(255,255,255,0.12)" />

          <path d={areaD} fill={`url(#${gradientId})`} />
          <path d={pathD} fill="none" stroke="#1ee087" strokeWidth="2.5" strokeLinecap="round" />

          {points.map((pt, idx) => {
            const x = getX(idx);
            const y = getY(pt.netWorth);
            const isHovered = hoveredMonth === idx;
            return (
              <g key={pt.month} onMouseEnter={() => setHoveredMonth(idx)} onMouseLeave={() => setHoveredMonth(null)} style={{ cursor: "pointer" }}>
                <circle cx={x} cy={y} r={isHovered ? 5 : 3} fill={isHovered ? "#ffffff" : "#1ee087"} />
                {idx % 3 === 0 && (
                  <text x={x} y={height - 10} fill="var(--muted)" fontSize="10" textAnchor="middle">
                    {pt.month}
                  </text>
                )}
              </g>
            );
          })}
        </svg>

        {hoveredMonth !== null && (
          <div style={{
            position: "absolute",
            top: 8,
            right: 12,
            padding: "4px 10px",
            backgroundColor: "rgba(7, 17, 13, 0.95)",
            border: "1px solid #1ee087",
            borderRadius: 6,
            fontSize: "0.8rem",
            color: "#e8f5ee"
          }}>
            <strong>{points[hoveredMonth].month}:</strong> {formatCurrency(points[hoveredMonth].netWorth, ccy)}
          </div>
        )}
      </div>
    </Card>
  );
}

export function CashFlowSankeyChart({
  income,
  expenses,
  savings,
  family,
  currencyCode
}: {
  income: number;
  expenses: number;
  savings: number;
  family: number;
  currencyCode?: string;
}) {
  const { baseCurrency } = useBaseCurrency();
  const ccy = currencyCode ?? baseCurrency;

  const total = Math.max(income, expenses + savings + family, 1);
  const expPct = Math.round((expenses / total) * 100);
  const savPct = Math.round((savings / total) * 100);
  const famPct = Math.round((family / total) * 100);
  const remPct = Math.max(0, 100 - expPct - savPct - famPct);

  return (
    <Card title="Monthly Cash-Flow Distribution">
      <p className="sentence">
        Visual flow of recorded monthly inflows into living expenses, family commitments, and wealth accumulation. Transfers between own accounts are excluded.
      </p>

      <div style={{ margin: "16px 0 12px 0" }}>
        <div style={{
          display: "flex",
          width: "100%",
          height: 28,
          borderRadius: 6,
          overflow: "hidden",
          border: "1px solid var(--line)"
        }}>
          {savPct > 0 && (
            <div style={{ width: `${savPct}%`, backgroundColor: "#1ee087" }} title={`Savings & Investments: ${formatCurrency(savings, ccy)} (${savPct}%)`} />
          )}
          {expPct > 0 && (
            <div style={{ width: `${expPct}%`, backgroundColor: "#f0b429" }} title={`Personal Expenses: ${formatCurrency(expenses, ccy)} (${expPct}%)`} />
          )}
          {famPct > 0 && (
            <div style={{ width: `${famPct}%`, backgroundColor: "#38bdf8" }} title={`Family Support: ${formatCurrency(family, ccy)} (${famPct}%)`} />
          )}
          {remPct > 0 && (
            <div style={{ width: `${remPct}%`, backgroundColor: "rgba(255,255,255,0.08)" }} title={`Unassigned / Remaining: ${remPct}%`} />
          )}
        </div>
      </div>

      <div className="grid four" style={{ fontSize: "0.85rem", gap: 10 }}>
        <div style={{ padding: "8px 10px", background: "rgba(30, 224, 135, 0.08)", borderRadius: 6, border: "1px solid #1ee087" }}>
          <div style={{ color: "#1ee087", fontWeight: 600 }}>Savings & Invest ({savPct}%)</div>
          <div style={{ fontWeight: 700, marginTop: 2 }}>{formatCurrency(savings, ccy)}</div>
        </div>
        <div style={{ padding: "8px 10px", background: "rgba(240, 180, 41, 0.08)", borderRadius: 6, border: "1px solid #f0b429" }}>
          <div style={{ color: "#f0b429", fontWeight: 600 }}>Living Expenses ({expPct}%)</div>
          <div style={{ fontWeight: 700, marginTop: 2 }}>{formatCurrency(expenses, ccy)}</div>
        </div>
        <div style={{ padding: "8px 10px", background: "rgba(56, 189, 248, 0.08)", borderRadius: 6, border: "1px solid #38bdf8" }}>
          <div style={{ color: "#38bdf8", fontWeight: 600 }}>Family Support ({famPct}%)</div>
          <div style={{ fontWeight: 700, marginTop: 2 }}>{formatCurrency(family, ccy)}</div>
        </div>
        <div style={{ padding: "8px 10px", background: "rgba(255,255,255,0.02)", borderRadius: 6, border: "1px solid var(--line)" }}>
          <div style={{ color: "var(--muted)", fontWeight: 600 }}>Total Inflow</div>
          <div style={{ fontWeight: 700, marginTop: 2 }}>{formatCurrency(income, ccy)}</div>
        </div>
      </div>
    </Card>
  );
}

export function FireSimulatorWidget({
  currentInvestments = 0,
  monthlyExpenses,
  currencyCode
}: {
  currentInvestments?: number;
  monthlyExpenses?: number;
  currencyCode?: string;
}) {
  const { baseCurrency } = useBaseCurrency();
  const ccy = currencyCode ?? baseCurrency;
  const defaultMonthly = monthlyExpenses && monthlyExpenses > 0 ? monthlyExpenses : 3000;

  const [annualSpend, setAnnualSpend] = useState(Math.round(defaultMonthly * 12));
  const [monthlyContribution, setMonthlyContribution] = useState(Math.max(100, Math.round(defaultMonthly * 0.35)));
  const [expectedReturn, setExpectedReturn] = useState(8);
  const [inflationRate, setInflationRate] = useState(3);
  const [swrPercent, setSwrPercent] = useState(4.0);

  const realRate = (1 + expectedReturn / 100) / (1 + inflationRate / 100) - 1;
  const fireTarget = swrPercent > 0 ? annualSpend / (swrPercent / 100) : 0;

  let years = 0;
  let accumulated = Math.max(0, currentInvestments);
  const annualSavings = monthlyContribution * 12;

  while (accumulated < fireTarget && years < 60 && (annualSavings > 0 || realRate > 0)) {
    accumulated = accumulated * (1 + realRate) + annualSavings;
    years++;
  }

  return (
    <Card title="Actuarial Financial Independence (FIRE) Simulator">
      <p className="sentence">
        Estimates your Financial Independence target in today&apos;s real purchasing power ({ccy}), adjusted for inflation and compounding returns.
      </p>

      <div className="grid two" style={{ gap: 16, marginTop: 14 }}>
        <div className="stack" style={{ gap: 12 }}>
          <label style={{ fontSize: "0.8rem", color: "var(--muted)", display: "block" }}>
            Desired Annual Living Expense ({ccy})
            <input
              type="number"
              min="0"
              step="any"
              value={annualSpend}
              onChange={(e) => setAnnualSpend(Math.max(0, Number(e.target.value) || 0))}
              style={{ marginTop: 4 }}
            />
          </label>

          <label style={{ fontSize: "0.8rem", color: "var(--muted)", display: "block" }}>
            Monthly Investment Contribution ({ccy})
            <input
              type="number"
              min="0"
              step="any"
              value={monthlyContribution}
              onChange={(e) => setMonthlyContribution(Math.max(0, Number(e.target.value) || 0))}
              style={{ marginTop: 4 }}
            />
          </label>

          <div className="grid three" style={{ gap: 10 }}>
            <label style={{ fontSize: "0.75rem", color: "var(--muted)" }}>
              Return: {expectedReturn}%
              <input type="range" min="2" max="25" value={expectedReturn} onChange={(e) => setExpectedReturn(Number(e.target.value))} style={{ width: "100%", marginTop: 4 }} />
            </label>
            <label style={{ fontSize: "0.75rem", color: "var(--muted)" }}>
              Inflation: {inflationRate}%
              <input type="range" min="0" max="25" value={inflationRate} onChange={(e) => setInflationRate(Number(e.target.value))} style={{ width: "100%", marginTop: 4 }} />
            </label>
            <label style={{ fontSize: "0.75rem", color: "var(--muted)" }}>
              SWR: {swrPercent.toFixed(1)}%
              <input type="range" min="2.5" max="6" step="0.5" value={swrPercent} onChange={(e) => setSwrPercent(Number(e.target.value))} style={{ width: "100%", marginTop: 4 }} />
            </label>
          </div>
        </div>

        <div style={{
          padding: "16px",
          borderRadius: 8,
          backgroundColor: "rgba(30, 224, 135, 0.05)",
          border: "1px solid rgba(30, 224, 135, 0.2)",
          display: "flex",
          flexDirection: "column",
          justifyContent: "center"
        }}>
          <div style={{ fontSize: "0.8rem", textTransform: "uppercase", letterSpacing: "0.08em", color: "var(--muted)" }}>
            FIRE Target ({swrPercent.toFixed(1)}% SWR)
          </div>
          <div style={{ fontSize: "1.8rem", fontWeight: 800, color: "#1ee087", marginTop: 4 }}>
            {formatCurrency(Math.round(fireTarget), ccy)}
          </div>
          <p className="sentence" style={{ marginTop: 8 }}>
            At this pace, with a <strong>{(realRate * 100).toFixed(1)}% real return</strong>, projected horizon:
          </p>
          <div style={{ fontSize: "1.5rem", fontWeight: 700, color: "#ffffff", marginTop: 2 }}>
            {years >= 60 ? "60+ years" : `${years} years (${new Date().getFullYear() + years})`}
          </div>
        </div>
      </div>
    </Card>
  );
}
