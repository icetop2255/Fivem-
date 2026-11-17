# PropGuardianEA: prop-firm evaluation strategy for NinjaTrader 8

An automated futures strategy built to attempt a **$1,500 profit target** without ever touching a **$1,000 intraday trailing drawdown**, and without exceeding **4 Mini / 40 Micro** contracts. Capital preservation comes first: the EA would rather take no trade than a trade that endangers the account.

> **Risk disclaimer.** No trading system can guarantee passing an evaluation or making a profit. Futures trading carries substantial risk of loss. Every result in this repository comes either from a simulator or from synthetic data used to test the mechanics. **Validate the EA on real historical data, Market Replay and a Sim account before using it on an evaluation.**

| Item | Value |
|---|---|
| Platform | NinjaTrader 8 (NinjaScript / C#) |
| Instruments | MES, MNQ, MGC, MCL (recommended); ES, NQ, GC, CL supported |
| Drawdown model (default) | Apex-style: real-time trailing on peak **open** equity, stops trailing at start + $100, breach measured on open equity. Fully configurable. |
| Account rules | Target $1,500 · Max DD $1,000 · 4 Mini / 40 Micro · min 1 day · scaling for PA |

## Repository layout

```
NinjaTrader8/Strategies/PropGuardianEA.cs   the EA (single file, install this)
docs/STRATEGY.md                            confirmations, strategy logic, risk design, instrument guidance
docs/CONFIGURATION.md                       every input + recommended initial settings per market
docs/BACKTESTING.md                         Strategy Analyzer, Market Replay, Python research backtester, optimization
docs/TROUBLESHOOTING.md                     common problems, restart recovery, emergency stop
research/                                   Python mirror of the EA for pass-rate studies (+ unit tests)
research/results/synthetic/                 mechanics-only runs on synthetic data (NOT performance evidence)
tools/check_strategy.sh                     Linux compile check of the .cs against API stubs
```

## Features

* **Risk engine.** Tracks closed balance, open equity, realized and unrealized P&L, the high-water mark and the trailing threshold in real time. It reports the remaining drawdown, the daily P&L and progress toward the target. The firm's methodology is configurable (intraday or end-of-day trailing or static, HWM with or without unrealized P&L, breach on open equity or closed balance, lock level), and you can override the values to match the firm's dashboard.
* **Locks.** Profit-target lock, daily loss lock, consecutive-loss lock, max trades per day, safety buffer (no trade can risk the remaining cushion), emergency flatten buffer, permanent breach lock, and manual emergency stop (property and chart buttons).
* **Sizing.** Contracts are sized from risk, using stop distance, slippage and commission. Hard caps of 4/40 are compiled in as constants. Exposure is capped account-wide in mini-equivalents. Profit-tier scaling only raises the cap when the cushion is healthy. Risk shrinks as drawdown grows and after losses, and the PA half-size rule is supported. If the budget can't cover one contract, the trade is skipped.
* **Strategy.** EMA 50/200 trend, session VWAP, HH/HL market structure, an RSI momentum zone, an ADX chop filter, a relative-volume filter, and S/R from swings plus the prior day's high and low. Setups are **breakout and retest** or a **liquidity sweep**, each with price-action confirmation, a 1R minimum room-to-target check and a maximum stop width.
* **Trade management.** Live-until-cancelled stop and target orders, break-even, an ATR trailing stop, and a **drawdown-aware stop** that can never sit beyond the trailing threshold.
* **Safety.** Session windows and a flatten time, a news blackout filter (manual times or dates), connection-loss lock with a reconnect grace period, duplicate-trade prevention, **state persistence and restart recovery** (adopts and protects open positions), and coordination between instances on the same account.
* **Dashboard.** A SharpDX on-chart panel with green, yellow and red indicators: balance, equity, daily P&L, total profit, target progress bar, remaining target, HWM, threshold, current and remaining drawdown, contracts and cap, open positions, daily trades, wins, losses and streak, trading days, connection, last signal and last block reason.

## Installation

1. Close any open NinjaScript Editor windows.
2. Copy `NinjaTrader8/Strategies/PropGuardianEA.cs` to
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`
3. In NinjaTrader: `New > NinjaScript Editor`, open **Strategies > PropGuardianEA**, and press **F5** to compile. The status bar should show no errors. *(This file was syntax- and type-checked against API stubs on Linux, not inside NinjaTrader. If NinjaTrader's compiler reports anything, see TROUBLESHOOTING.md.)*
4. Open a chart, for example **MES 12-26, 5 Minute**, with the trading-hours template **CME US Index Futures ETH**.
5. Right-click the chart, choose **Strategies**, add **PropGuardianEA**, then:
   * Select your **evaluation account**.
   * Set `Starting balance` to your account size and check the `02 Drawdown Methodology` inputs against your firm's rules.
   * Set `Commission per contract RT` to your fees.
   * For the very first run on a new evaluation, set `Reset persisted state on start = true`, then set it back to false.
   * `Start behavior`: **Wait until flat** (normal) or **Adopt account position** (after a crash, if a position is open).
   * Check **Enabled**, then click **OK**.
6. Confirm that the dashboard's **DD Threshold** matches your firm's dashboard before the first trade.

Configuration: [docs/CONFIGURATION.md](docs/CONFIGURATION.md) · Strategy: [docs/STRATEGY.md](docs/STRATEGY.md) · Backtesting: [docs/BACKTESTING.md](docs/BACKTESTING.md) · Troubleshooting: [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md)

## Recommended initial settings

Use the defaults, which are already tuned for this account, on **micro** contracts:

* Risk per trade $120 (and at most 15% of the remaining drawdown), safety buffer $200, emergency buffer $75
* Daily loss limit $300, max 3 consecutive losses, max 4 trades per day
* 2R target, break-even at 1R, ATR trail from 1.5R, drawdown-aware stop **on**
* MES/MNQ windows 09:35–11:30 and 13:30–15:45 ET, flatten at 15:55, news blackout around 08:30 and 10:00 plus any dated events you enter
* Scaling tiers `0:2,500:3,1000:4` (mini-equivalents), PA half-size rule on

Suggested rollout: **Strategy Analyzer (12+ months, 1-tick fill resolution) → Python rolling-start study on the same data → 2–4 weeks of Market Replay/Sim → evaluation.**

## Testing done in this repository

* `tools/check_strategy.sh`: the strategy compiles (Mono `mcs`) against stubs of the NinjaTrader, WPF and SharpDX API surface it uses.
* `python -m unittest discover -s research/tests`: 22 tests covering trailing-drawdown math (every methodology mode, lock, breach basis), sizing caps (4/40 never exceeded, tiers, PA rule, reductions), simulator properties (no breach, caps, daily limits, risk budget), random no-edge entries never breaching, and a gap-through-stop failure being detected.
* Mechanics runs on 250 days of **synthetic** regime-switching data for MES, MNQ, MGC and MCL (`research/results/synthetic/`). These confirm the locks and sizing behave correctly. They do **not** measure real-market edge. Real-data backtests need exported historical data (see BACKTESTING.md). None was available in the build environment, so **no real-market performance figures are claimed**.
