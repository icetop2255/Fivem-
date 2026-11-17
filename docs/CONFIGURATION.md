# Configuration and recommended initial settings

All inputs appear in the strategy dialog, grouped 01–09. Defaults are already set to the **recommended evaluation settings** for a $1,500 target / $1,000 intraday trailing drawdown account. Items marked ⚠ **must** be checked for your account.

## 01 Account Rules

| Input | Default | Notes |
|---|---|---|
| ⚠ Starting balance | 25,000 | Your evaluation's starting account size. Threshold, target and scaling are all measured from it. |
| Profit target | 1,500 | |
| Max drawdown | 1,000 | |
| Max Mini / Micro contracts | 4 / 40 | Hard-capped in code; it can't be raised. |
| Minimum trading days | 1 | Shown on the dashboard. |
| ⚠ Account phase | Evaluation | Switch to `PerformanceAccount` after passing (this disables the target lock and enables the PA rules). |
| Contract class | Auto | Auto-detects MES/MNQ/MGC/MCL as micros. |

## 02 Drawdown Methodology

| Input | Default | Notes |
|---|---|---|
| Trailing mode | IntradayRealTime | See STRATEGY.md §1 for each firm variant. |
| HWM includes unrealized | true | Apex-style. |
| Breach checked on open equity | true | |
| Trail lock mode / offset | LockAtStartPlusOffset / 100 | Threshold stops trailing at start + $100. |
| ⚠ HWM override / Threshold override | 0 | **If the account already has a trading history**, copy the firm dashboard's values here on first start. Set them back to 0 once the EA's dashboard matches. |
| Use broker account values (live) | true | Live balance and unrealized P&L come from the account, so manual trades and other instruments are included. |

## 03 Risk Management (recommended)

| Input | Conservative | **Default (recommended)** | Faster (more risk) |
|---|---|---|---|
| Risk per trade ($) | 80 | **120** | 150 |
| Risk cap % of cushion | 10 | **15** | 20 |
| Safety buffer ($) | 300 | **200** | 150 |
| Emergency flatten buffer ($) | 100 | **75** | 50 |
| Daily loss limit ($) | 200 | **300** | 400 |
| Max consecutive losses | 2 | **3** | 3 |
| Max trades/day | 3 | **4** | 5 |
| Reward:risk | 2.0 | **2.0** | 2.5 |

With the defaults, the drawdown absorbs about 6 full-size losses before the safety buffer blocks new trades. The loss-streak and low-cushion reductions make it closer to 8–10, because later losses are smaller. Reaching +$1,500 needs about 6–7 full 2R winners net of losers.

* ⚠ **Commission per contract RT**: enter your firm's all-in round-turn fee (micros are typically $1.00–$1.80, minis $4–$5).
* **Daily profit cap**: off by default. If your PA has a consistency rule (for example "no single day > 30% of total profit"), set a cap such as $450.

## 04 Trade Management

Defaults: 2-tick stop buffer, stop between 0.5 and 2.5 × ATR, break-even at 1R (+2 ticks), ATR trail (1.5 × ATR) from 1.5R, drawdown-aware stop **on** (leave it on), minimum stop distance 2 ticks.

## 05 Strategy

Leave these at their defaults until you have real backtest evidence for a change. The ones most worth testing: `Min ADX` (15–25), `Reward:risk`, `Breakout volume multiple` (1.0–1.5), `Swing strength` (2–5).

## 06 Sessions & News (per-market recommendations, Eastern time)

| Market | Window 1 | Window 2 | Flatten | Daily news times |
|---|---|---|---|---|
| MES / MNQ | 0935–1130 | 1330–1545 | 1555 | 0830,1000 |
| MGC | 0835–1130 | off (0) | 1325 | 0830,1000 |
| MCL | 0905–1130 | 1145–1415 | 1425 | 0830,1000,1030* |

\* 10:30 is the EIA crude inventory release (Wednesdays). Adding it daily is the conservative option.

**News filter.** NinjaTrader has no reliable built-in economic calendar API for strategies, so the EA uses times you enter:
* `Daily news times` blacks out recurring release times every day.
* `Dated news events` takes one-off events, comma-separated in `yyyy-MM-dd HH:mm` ET, for example `2026-12-09 14:00, 2026-12-11 08:30`. Each week, copy FOMC, CPI, NFP, PPI, retail sales and GDP times from an economic calendar.
* `Flatten before news = true` exits open trades at the start of a blackout.

`Trading time zone id` must be a Windows time-zone ID (default `Eastern Standard Time`, which handles DST automatically). The windows are converted from your NinjaTrader display time zone, so no manual offset is needed.

## 07 Scaling (PA)

Defaults: `0:2,500:3,1000:4`, a scale-up gate at 80% cushion, half risk below 60% cushion, ×0.75 per consecutive loss, and the PA half-contract rule **on**. For a PA, enter your firm's published scaling table as tiers.

## 08 Safety

| Input | Use |
|---|---|
| EMERGENCY STOP | Set to true and re-apply the strategy to halt and flatten. The chart button does the same instantly. |
| Only one position per account | Recommended **true** when running the EA on several charts. |
| Flatten whole account on breach | true |
| Reconnect grace (s) | 60. No entries for this long after a reconnection. |
| ⚠ Reset persisted state on start | Use **once** when starting a brand-new evaluation, then set it back to false. |
| State key | Use a different key per evaluation if they share an account name. |

## Running several markets at once

Run one instance per chart (for example MES and MNQ) on the **same account**. The instances share the account-level state file (HWM, threshold, locks), and the account-wide contract count stays within 4 mini-equivalents. With `Only one position per account = true`, only one market can be in a trade at a time. This is recommended, because correlated index positions compound drawdown.
