# PropGuardianEA: strategy and risk design

This document covers the pre-development confirmations, the strategy logic, and the reasoning behind every risk control.

---

## 1. Confirmed development decisions

| Question | Decision | How the code handles it |
|---|---|---|
| Trading platform | **NinjaTrader 8**, NinjaScript strategy in C# | `NinjaTrader8/Strategies/PropGuardianEA.cs` |
| Futures instruments | **ES/MES, NQ/MNQ, GC/MGC, CL/MCL** | Mini vs micro is detected from the root symbol, and contract caps and sizing adjust automatically. Micros are strongly recommended (see §5). |
| Trailing-drawdown methodology | **Apex-style intraday trailing**: the high-water mark (HWM) follows the peak of real-time equity *including unrealized profit*. The threshold is HWM − $1,000 and **stops trailing once it reaches starting balance + $100**. | `Trailing mode = IntradayRealTime`, `HWM includes unrealized = true`, `Trail lock mode = LockAtStartPlusOffset`, `Trail lock offset = 100`. |
| Open equity vs closed balance | **Open equity**: the account fails the moment live equity, including open trades, touches the threshold. | `Breach checked on open equity = true`. |

> **Verify with your firm.** Firms change their rules, and "intraday trailing" differs between firms and even between plans at the same firm. Every element is a separate input (see the table below). Before you go live, compare the EA's dashboard values for **HWM** and **DD Threshold** with your firm's dashboard. If they differ, enter the firm's numbers in `Threshold override` and `HWM override`. The firm's numbers always win.

### Drawdown methodology settings

| Firm rule | Setting |
|---|---|
| Threshold trails peak open equity in real time (Apex, most "intraday trailing" plans) | `IntradayRealTime` + `HWM includes unrealized = true` |
| Threshold trails peak *closed* balance only | `IntradayRealTime` + `HWM includes unrealized = false` |
| End-of-day trailing (Topstep-style "EOD drawdown") | `EndOfDay`: the HWM updates from the session's closing balance |
| Static drawdown | `Static` |
| Trailing stops at the starting balance | `LockAtStartPlusOffset` with offset `0` |
| Trailing stops at starting balance + $100 (Apex) | `LockAtStartPlusOffset` with offset `100` |
| Trailing never stops | `NeverLock` |
| Breach counted on open equity | `Breach checked on open equity = true` |
| Breach counted on closed balance only | `false` |

### Why the Apex-style rule matters for strategy design

With an open-equity trailing HWM, **unrealized profit you give back is drawdown**. A trade that runs +$600 and then stops out at −$150 uses up **$750** of the $1,000 allowance, even though the account only lost $150. The EA addresses this directly in three ways:

1. A **drawdown-aware stop**: the stop is continuously tightened so that being stopped out can never take equity below threshold + emergency buffer.
2. **Break-even** at 1R and an **ATR trailing stop** from 1.5R, so large open profits are protected.
3. **Close the trade when the profit target is hit in open equity**, so a winner can't turn back into a loser after the goal is reached.

---

## 2. Strategy: multi-confluence trend continuation

The EA trades **with the established trend** and enters only at a **defined level** after **liquidity has been taken or a breakout has been confirmed by a retest**. It takes few trades on purpose. In the synthetic mechanics tests it averaged about one signal every 5–10 sessions per market.

### Mandatory filters (all must pass)

| # | Filter | Rule (long; short is the mirror image) | Purpose |
|---|---|---|---|
| R1 | Chop filter | ADX(14) ≥ 18 **and** price crossed EMA50 no more than 3 times in the last 30 bars | Avoid choppy markets |
| R2 | Activity filter | ATR ≥ 4 ticks **and** SMA(volume, 20) ≥ 0.7 × SMA(volume, 100) | Avoid dead and low-volume conditions |
| 1 | Trend | Close > EMA200, EMA50 > EMA200, and EMA50 rising (vs 3 bars ago) | Trend following |
| 2 | VWAP | Close > session VWAP (computed internally, resets each CME session) | Institutional fair-value alignment |
| 3 | Market structure | The last two confirmed swing highs are rising **and** the last two swing lows are rising (HH + HL) | Structure agrees with the trend |
| 4 | RSI | RSI(14) between 50 and 70 | Momentum confirmed but not exhausted |
| 5 | Price action | The signal bar is a strong bullish close (top 40% of its range), a bullish engulfing, or a hammer/pin bar | Price-action confirmation |

### Setups (at least one must be present)

**A. Breakout and retest.** Within the last 10 bars, a candle **closed** at least 1 tick above a resistance level (a confirmed swing high or the prior day's high) on volume ≥ 1.2× average, having closed at or below it on the bar before. Since then, no candle has closed back below the level by more than the 4-tick tolerance. The signal bar retests the level (its low comes within 4 ticks of it) and closes above it.
*Stop:* below the lowest low since the breakout (or the level itself, if lower), minus a 2-tick buffer.

**B. Liquidity sweep.** The signal bar runs at least 2 ticks below a support level (a swing low or the prior day's low), triggering resting sell stops, and then **closes back above** the level. Its low must be the lowest of the last 5 bars, meaning a real stop run.
*Stop:* 2 ticks below the sweep wick.

### Entry quality checks

* The stop distance is widened to at least 0.5 × ATR (to avoid noise stop-outs). **If the structural stop needs more than 2.5 × ATR, the trade is skipped** (a high-risk entry).
* **Room to target:** the nearest opposing support/resistance level must be at least 1R away. Otherwise the trade is skipped.
* Target = 2R from the actual fill. Break-even at 1R (+2 ticks). ATR trailing from 1.5R.

### Avoiding overtrading

* At most 4 trades per day, at least 3 bars between trades, and a 6-bar cool-down after a loss.
* The day locks after 3 consecutive losses.
* Trades only during the configured windows (default 09:35–11:30 and 13:30–15:45 ET for ES/NQ). Positions are flattened at 15:55.
* News blackouts (default: 10 minutes before to 15 minutes after 08:30 and 10:00 ET every day). Any dated events you add (FOMC, CPI, NFP) work the same way.

---

## 3. Risk management stack (order of precedence)

| Layer | Control | Default |
|---|---|---|
| Hard limit | Contracts can never exceed **4 mini / 40 micro**. These are compile-time constants, so inputs above them are clamped. | 4 / 40 |
| Hard limit | Account-wide exposure in mini-equivalents (live): positions on all instruments count toward the 4-mini limit | on |
| Account | **Breach detection**: flatten everything, lock permanently (persisted), and optionally flatten the whole account | — |
| Account | **Emergency flatten** when the cushion drops to the buffer | $75 |
| Account | **Safety buffer**: no new trade unless *cushion − full trade risk ≥ buffer* | $200 |
| Account | **Profit-target lock** when the closed balance reaches start + $1,500 + $25 buffer and the position is flat | on |
| Day | **Daily loss limit** on open + closed P&L: flatten and lock the day | $300 |
| Day | **Max consecutive losses**: lock the day | 3 |
| Day | Max trades per day | 4 |
| Day | Optional **daily profit cap** (useful for PA consistency rules) | off |
| Trade | Risk per trade = min($120, 15% of cushion), reduced further by the scaling factors below | $120 |
| Trade | Drawdown-aware stop, break-even, ATR trail | on |

### Position sizing formula

```
per_contract_risk = (stop_distance + slippage_ticks × tick) × point_value + commission_RT
budget = min(RiskPerTrade, RiskPct × cushion)
budget ×= 0.5                       if cushion < 60% of max DD          (exposure reduction)
budget ×= 0.75 ^ consecutive_losses                                       (loss-streak reduction)
budget  = min(budget, cushion − SafetyBuffer, DailyLossLimit + today's P&L)
contracts = floor(budget / per_contract_risk), capped by the scaling tier, the PA rule, account usage and 4/40
contracts = 0  →  the trade is skipped (never forced)
```

Because no trade can risk more than *cushion − safety buffer*, and the drawdown-aware stop follows the trailing threshold, **only a price gap through the stop can cause a breach** (for example a halt, a limit move, or a disconnect with no broker-side stop). The unit tests show this: random no-edge entries lose money but never breach, while a hand-built 100-point gap is detected as a breach.

## 4. Scaling system (evaluation and PA)

* **Profit tiers** (`Scaling tiers`, in mini-equivalents): `0:2,500:3,1000:4` → up to 2 minis / 20 micros until +$500, then 3 / 30, and 4 / 40 from +$1,000.
* **Scale-up gate:** a higher tier only applies while the cushion is ≥ 80% of the max drawdown **and** there's no active losing streak.
* **Scale-down:** risk is halved below 60% cushion and reduced by 25% per consecutive loss.
* **PA rule:** `PA: half contracts until threshold locks` limits the account to half the maximum contracts until the trailing threshold stops trailing. This mirrors the common Apex PA restriction. Check your firm's current PA scaling table and adjust the tiers to match.
* Contract size is always the **minimum** of the risk-based size and every cap. Scaling raises the ceiling, never the risk per trade.

## 5. Instrument guidance for a $1,000 drawdown

| Market | Typical 5-min ATR | $ per point (micro / mini) | 1-contract risk at a 1.5×ATR stop (micro / mini) | Recommendation |
|---|---|---|---|---|
| ES / MES | 4–8 pts | $5 / $50 | ~$45 / ~$450 | **MES**. ES risk per contract is close to half the account's drawdown. |
| NQ / MNQ | 15–35 pts | $2 / $20 | ~$75 / ~$750 | **MNQ only**. NQ at 1 contract can lose most of the cushion. |
| GC / MGC | 2–5 $ | $10 / $100 | ~$60 / ~$600 | **MGC** |
| CL / MCL | 0.08–0.20 $ | $100 / $1,000 | ~$20 / ~$200 | **MCL**. Avoid the 10:30 ET Wednesday EIA report. |

With $120 of risk per trade, mini contracts will usually size to **0**, so the EA skips the trade rather than over-risking. That is intended behavior.

## 6. Honest expectations

* No strategy can guarantee passing an evaluation, and nothing in this repository claims it will.
* Multi-filter trend systems trade rarely and have streaky equity. At the defaults, expect roughly 1–3 trades per week per market.
* The synthetic tests in `research/results/synthetic` check **mechanics only**. Real profitability can only be judged on real historical data (see [BACKTESTING.md](BACKTESTING.md)) and then in Sim / Market Replay forward testing.
