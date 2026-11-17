# PropGuardian backtest - MGC_synthetic_mechanics

> **SYNTHETIC DATA - this run only verifies that the EA's mechanics and risk locks behave correctly. It says NOTHING about real-market profitability or the probability of passing an evaluation.**

## Run

| Item | Value |
|---|---|
| source | synthetic seed=7 days=250 |
| instrument | MGC |
| bars | 69000 |
| first_bar | 2025-01-05 18:05:00-05:00 |
| last_bar | 2025-12-19 17:00:00-05:00 |
| signals_generated | 43 |
| runtime_s | 29.50 |
| profit_target | 1,500.00 |
| max_drawdown | 1,000.00 |
| trail_mode | IntradayRealTime |
| risk_per_trade | 120.00 |

## Trade statistics (continuous run with evaluation resets)

| Metric | Value |
|---|---|
| total_trades | 24 |
| win_rate | 0.417 |
| profit_factor | 0.746 |
| net_profit | -161.50 |
| avg_win | 47.37 |
| avg_loss | -45.37 |
| avg_rr_realized | 1.04 |
| avg_r_multiple | 0.032 |
| expectancy_per_trade | -6.73 |
| max_consecutive_losses | 3 |
| max_closed_drawdown | 373.22 |
| long_trades | 12 |
| short_trades | 12 |
| by_setup | {'Breakout-Retest': 20, 'Liquidity-Sweep': 4} |
| by_exit | {'target': 6, 'stop': 16, 'stop level reached intrabar': 2} |
| max_intraday_open_equity_dd | 373.22 |

## Daily performance

| Metric | Value |
|---|---|
| calendar_sessions | 250 |
| sessions_traded | 24 |
| positive_days_pct | 0.417 |
| avg_day_pnl_traded | -6.73 |
| best_day | 204.78 |
| worst_day | -129.14 |
| best_day_share_of_net | nan |

## Evaluation attempts (sequential: restart after each pass/fail)

| Metric | Value |
|---|---|
| attempts_finished | 0 |
| passed | 0 |
| failed | 0 |
| still_open | 1 |
| pass_rate | nan |
| avg_trading_days_to_pass | nan |
| avg_calendar_days_to_pass | nan |
| median_min_cushion | 430.62 |

## Rolling-start study (independent evaluation started every trading day)

| Metric | Value |
|---|---|
| attempts_finished | 0 |
| passed | 0 |
| failed | 0 |
| still_open | 63 |
| pass_rate | nan |
| avg_trading_days_to_pass | nan |
| avg_calendar_days_to_pass | nan |
| median_min_cushion | 545.28 |

## Market-condition breakdown

| Regime | Trades | Net P&L | Win rate | Avg P&L |
|---|---|---|---|---|
| range | 4 | -152.84 | 25.0% | -38.21 |
| trend_down | 9 | -33.94 | 44.4% | -3.77 |
| trend_up | 10 | 60.24 | 50.0% | 6.02 |
| volatile | 1 | -34.96 | 0.0% | -34.96 |

## Risk locks triggered

| Lock | Count |
|---|---|
| none | 0 |

## Signals not taken (gate reasons)

| Reason | Count |
|---|---|
| news blackout | 11 |
| position open | 6 |
| min bars between trades | 2 |

_Generated 2026-11-17 11:05. Past or simulated results do not guarantee future results or passing an evaluation._
