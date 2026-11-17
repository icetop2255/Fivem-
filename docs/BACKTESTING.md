# Backtesting and optimization

There are two complementary ways to test the EA:

1. **NinjaTrader Strategy Analyzer**: runs the actual EA code. Use it for final validation.
2. **Python research backtester** (`research/`): a line-by-line port of the signal and risk engine. Use it for quick pass-rate studies, rolling-start evaluations, and breakdowns by market condition.

---

## A. NinjaTrader 8 Strategy Analyzer

### Data

1. Connect to a data feed that provides historical tick or minute data. NinjaTrader's free Kinetick/"NinjaTrader Continuum" data, Rithmic, or your firm's Tradovate/Rithmic feed all work.
2. Download data with `Control Center > Tools > Historical Data > Load`: the instrument (e.g. `MES 12-26`), **1 Minute** and **Tick** (tick data is needed for Tick Replay / high fill resolution), covering at least 12 months.
3. Use the **merge policy "Merge back adjusted"** (`Tools > Options > Market data`) so continuous contracts span rollovers.

### Run

1. `New > Strategy Analyzer`, then select **PropGuardianEA**.
2. Settings:
   * Instrument: `MES 12-26` (or MNQ/MGC/MCL), **5 Minute** bars, Last.
   * Trading hours template: **CME US Index Futures ETH** (index futures), **CME Metals ETH**, or **Nymex Energy ETH**. The EA's own time windows restrict entries to RTH.
   * Date range: at least 12 months, ideally 2–3 years, so it covers different regimes.
   * **Order fill resolution: High, 1 Tick** (much more realistic stop and target fills).
   * Commission: create a commission template that matches your firm (e.g. $0.62 per side for micros).
   * Slippage: 1 tick.
   * Include commission: **true**.
3. Leave `Backtest: simulate evaluation resets = true`. After each simulated pass or fail, the EA starts a new evaluation at the next session and prints a summary to the **NinjaScript Output** window:

```
===== PropGuardianEA BACKTEST EVALUATION SIMULATION (MES 12-26) =====
Attempts finished: 9   Passed: 5   Failed: 4   Pass rate: 55.6%
Trading days to pass: avg 14.2  min 4  max 31
```

(Illustrative format only, not a result.)

4. Read the standard Strategy Analyzer **Summary** tab for win rate, profit factor, max drawdown, average win/loss ratio, total trades, and max consecutive losers. The **Trades** and **Periods > Daily** tabs give daily performance.

### Bar-level vs. tick-level drawdown

With bar data, the EA can't know whether a bar's high or low printed first. It assumes the **worst order for a trailing drawdown**: the favorable extreme first (raising the high-water mark), then the adverse extreme. This makes bar-level backtests *pessimistic*. For an exact intrabar replay, enable **Tick Replay** on the data series. The EA then runs on every tick, exactly as it does live.

### Market Replay (strongly recommended before any live use)

`Connections > Playback`, then download replay data for 10–20 recent sessions and run the EA on a chart. This exercises the real order flow: stop/target submission, break-even and trailing changes, flatten-time exits, the chart buttons, and the dashboard.

---

## B. Python research backtester

Requirements: Python 3.10+, `numpy`, `pandas` (`pip install -r research/requirements.txt`).

### Export real data from NinjaTrader

`Tools > Historical Data > Export`: select the instrument, **Minute** type, **Last**, and a date range, then export. The result is a file such as `MES 12-26.Last.txt` in the format `yyyyMMdd HHmmss;open;high;low;close;volume`.

NinjaTrader exports timestamps in the time zone configured in `Tools > Options > General`. Pass that zone with `--data-tz`.

### Run

```bash
# 1-minute export -> 5-minute bars, rolling-start evaluation study
python research/run_backtest.py --csv "MES 12-26.Last.txt" --instrument MES \
       --data-tz America/New_York --bar-minutes 5 --rolling

# Parameter variations (any Config field)
python research/run_backtest.py --csv mnq.txt --instrument MNQ --bar-minutes 5 \
       --set risk_per_trade=100 --set reward_risk=1.8 --set min_adx=20 --tag mnq_rr18

# Mechanics check on synthetic data (no real-market meaning)
python research/run_backtest.py --synthetic --days 250 --instrument MES --rolling
```

Outputs go to `research/results/`: a Markdown report, a JSON file, and a per-trade CSV.

### What the report contains

| Section | Metrics |
|---|---|
| Trade statistics | Win rate, profit factor, net profit, average win/loss, **average realized R:R**, average R multiple, expectancy, **total trades**, **max consecutive losses**, max closed drawdown, max open-equity drawdown, breakdown by setup and exit reason |
| Daily performance | Sessions traded, % positive days, average day, best and worst day, best-day share of net profit (consistency rules) |
| Evaluation attempts | Sequential attempts (restart after each pass/fail): passes, fails, **pass rate**, trading and calendar days to pass, median minimum cushion |
| Rolling-start study | An independent evaluation started on **every trading day**. This gives a distribution of outcomes instead of one path-dependent result, and is the best single estimate of "probability of reaching +$1,500 before −$1,000". |
| Market conditions | P&L, win rate, and trade count split by day type: trend up, trend down, range, volatile (classified from RTH open, high, low, close vs. the 20-day median range) |
| Locks and gates | How often each risk lock fired and why signals were not taken |

### Fill model (conservative)

* Entry at the next bar's open ± 1 tick of slippage. Stops fill at the stop price ∓ 1 tick, or at the open if the bar gaps through.
* Targets need the price to trade *through* the limit price.
* If both stop and target are touched in the same bar, the **stop** is assumed to fill first.
* Commission per contract per round turn comes from `config.py` (adjust it to your firm's fees).

### Known differences from the NinjaScript version

* Python executes queued flatten decisions at the next bar's open. NinjaTrader also does this in bar-close backtests, but acts immediately on the next tick in real time.
* Live-only features (connection handling, account-wide exposure, persistence, chart buttons) are not simulated.
* Small numerical differences in indicator warm-up are possible. Always confirm final settings in the Strategy Analyzer.

---

## C. Optimization: avoid curve-fitting

1. **Optimize few parameters**: `reward_risk` (1.5–2.5), `min_adx` (15–25), `trail_atr_mult` (1.0–2.0), `risk_per_trade` (80–150). Leave structural parameters (EMA 50/200, RSI 14) alone.
2. **Walk-forward**: optimize on months 1–9, validate on months 10–12, and roll forward (the Strategy Analyzer has a *Walk Forward Optimization* mode).
3. **Optimize the right objective.** For an evaluation, pick the parameter set with the **highest rolling-start pass rate and the highest median minimum cushion**, not the highest net profit.
4. **Accept a parameter set only if its neighbors also perform well** (a stable plateau, not a spike).
5. A minimum sample before trusting a result: **≥ 100 trades and ≥ 30 rolling-start attempts** per market.
6. Test separately in trending years, range-bound years, and high-volatility periods (for example 2020, 2022, and the 2024–2026 regimes).
