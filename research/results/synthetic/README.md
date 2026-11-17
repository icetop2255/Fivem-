# Synthetic mechanics runs: not performance evidence

These runs use 250 trading days of **random, regime-switching synthetic prices** (`propguardian.data.synthetic_bars`, seed 7) at default settings. Synthetic random walks contain no exploitable structure, so roughly break-even or slightly negative P&L is the expected outcome. **These numbers say nothing about real-market profitability or the chance of passing an evaluation.**

What they *do* verify:

| Market | Trades | Win% | PF | Net $ | Max consec. losses | Max open-equity DD | Breaches | Rolling starts (open/pass/fail) | Median min. cushion |
|---|---|---|---|---|---|---|---|---|---|
| MES | 33 | 39% | 0.56 | -362 | 6 | 565 | 0 | 63/0/0 | 476 |
| MNQ | 27 | 33% | 1.25 | 132 | 5 | 426 | 0 | 63/0/0 | 513 |
| MGC | 24 | 42% | 0.75 | -161 | 3 | 373 | 0 | 63/0/0 | 545 |
| MCL | 5 | 40% | 0.32 | -262 | 2 | 262 | 0 | 63/0/0 | 482 |

* **Zero drawdown breaches** in every continuous run and every rolling-start attempt. With no edge, the account bleeds slowly instead of failing, which is the intended capital-preservation behavior.
* Selectivity: about one trade every 8–10 sessions per market. The EA does not force trades.
* Contract caps, daily trade limits and per-trade risk budgets were respected on every trade (see the unit tests).
* "Open" attempts mean neither +$1,500 nor −$1,000 was reached within the data window.

To get meaningful numbers, run the same command on **real exported NinjaTrader data** (see `docs/BACKTESTING.md`).
