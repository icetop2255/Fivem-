// =====================================================================================================
//  PropGuardianEA  -  Prop-firm evaluation strategy for NinjaTrader 8 (NinjaScript, C#)
// -----------------------------------------------------------------------------------------------------
//  Purpose : Attempt to reach a $1,500 profit target while never breaching a $1,000 intraday trailing
//            drawdown, never exceeding 4 Mini / 40 Micro contracts, and obeying every lock in this file.
//  Markets : ES/MES, NQ/MNQ, GC/MGC, CL/MCL (any CME futures instrument works; micros strongly preferred
//            for a $1,000 drawdown account - see docs/STRATEGY.md).
//
//  Architecture (all in this one file so installation is a single copy):
//    1. Risk engine      - closed balance, open equity, high-water mark, trailing threshold (configurable
//                          methodology), cushion, breach detection, daily limits, profit-target lock.
//    2. Position sizing  - risk-based contracts, firm hard caps, account-wide cap, PA scaling tiers,
//                          drawdown-based exposure reduction.
//    3. Signal engine    - EMA50/200 trend, VWAP, market structure (HH/HL, LH/LL), RSI, ADX/chop filter,
//                          relative-volume filter, S/R levels, breakout-and-retest, liquidity sweeps,
//                          price-action confirmation, room-to-target check.
//    4. Trade manager    - protective stop + target (live-until-cancelled), break-even, ATR trailing,
//                          drawdown-aware stop (a stop can never sit beyond the trailing threshold).
//    5. Safety layer     - session/news filters, connection-loss lock, duplicate prevention, manual
//                          emergency stop + chart buttons, state persistence and restart recovery.
//    6. Dashboard        - SharpDX panel with green / yellow / red status indicators.
//
//  DISCLAIMER: No strategy can guarantee passing an evaluation. Futures trading involves substantial risk
//  of loss. Validate in Sim / Market Replay before any live or evaluation use.
// =====================================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

// Enums live outside the strategy class (NinjaTrader recommendation for property-grid serialization).
namespace PropGuardian
{
    /// <summary>How the drawdown threshold follows the account's high-water mark.</summary>
    public enum DrawdownTrailMode
    {
        /// <summary>HWM updates in real time (every tick / bar), threshold trails it immediately.</summary>
        IntradayRealTime,
        /// <summary>HWM only updates from the end-of-session balance; threshold is still enforced in real time.</summary>
        EndOfDay,
        /// <summary>Threshold fixed at StartingBalance - MaxDrawdown, never trails.</summary>
        Static
    }

    /// <summary>When (if ever) the trailing threshold stops trailing.</summary>
    public enum TrailLockMode
    {
        /// <summary>Stops trailing once threshold reaches StartingBalance + TrailLockOffset (Apex: +$100; offset 0 = lock at start).</summary>
        LockAtStartPlusOffset,
        /// <summary>Threshold trails the HWM forever.</summary>
        NeverLock
    }

    public enum AccountPhase { Evaluation, PerformanceAccount }

    public enum ContractClass { Auto, Mini, Micro }
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class PropGuardianEA : Strategy
    {
        // =============================================================================================
        //  HARD LIMITS - deliberately constants. Inputs are clamped to these and can never exceed them.
        // =============================================================================================
        private const int    FIRM_MAX_MINI       = 4;
        private const int    FIRM_MAX_MICRO      = 40;
        private const double MICRO_PER_MINI      = 10.0;
        private const string SIG_LONG            = "PG_Long";
        private const string SIG_SHORT           = "PG_Short";
        private const string SIG_STOP            = "PG_Stop";
        private const string SIG_TARGET          = "PG_Target";
        private const string SIG_RECOVERY_STOP   = "PG_RecStop";
        private const string SIG_RECOVERY_TARGET = "PG_RecTarget";

        private static readonly object FileLock = new object();
        private static readonly HashSet<string> MicroRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "MES", "MNQ", "MYM", "M2K", "MGC", "MCL", "SIL", "MHG", "MBT", "MET", "M6E", "M6A", "M6B", "MJY", "MSF", "MNG", "QM", "QG" };

        // ---------------------------------------------------------------- indicators
        private EMA emaFast, emaSlow;
        private RSI rsi;
        private ATR atr;
        private ADX adx;
        private SMA volSma, volSmaLong;
        private SessionIterator sessionIterator;
        private TimeZoneInfo tradingTz;

        // ---------------------------------------------------------------- market structure / levels
        private class SwingPoint { public int Bar; public double Price; }
        private readonly List<SwingPoint> swingHighs = new List<SwingPoint>();
        private readonly List<SwingPoint> swingLows  = new List<SwingPoint>();
        private double vwapPV, vwapVol, lastClosedVwap = double.NaN;
        private double curDayHigh = double.MinValue, curDayLow = double.MaxValue;
        private double priorDayHigh = double.NaN, priorDayLow = double.NaN;
        private int    lastProcessedBar = -1;

        // ---------------------------------------------------------------- risk engine state
        private double evalBase;              // starting balance of the current evaluation attempt
        private double hwm;                   // high-water mark
        private double threshold;             // liquidation / trailing threshold
        private bool   thresholdLocked;
        private bool   accountFailed;
        private bool   targetReached;
        private double closedBalance, openEquity, cushion, dailyPnL, dayStartEquity;
        private DateTime tradingDay = DateTime.MinValue;
        private bool   dailyLocked;
        private string dailyLockReason = "";
        private int    tradingDaysCount;
        private bool   manualHalt;

        // ---------------------------------------------------------------- trade statistics
        private int dailyTrades, dailyWins, dailyLosses, totalWins, totalLosses, consecutiveLosses;
        private int lastCountedTradeIdx;
        private int lastEntryBar = -1000, lastExitBar = -1000, lastLossBar = -1000, lastSignalBar = -1;

        // ---------------------------------------------------------------- trade management
        private Order entryOrder, stopOrder, targetOrder;
        private double pendingStopPrice, pendingRR, initialRiskPoints, currentStopPrice, bestPriceSinceEntry;
        private bool   entryCounted, recoveryProtectionNeeded;

        // ---------------------------------------------------------------- live / connection
        private bool     isLiveContext;
        private bool     liveInitPending;
        private bool     flattenPending;
        private double   realizedAtRealtimeStart;
        private double   liveBaseBalance;
        private bool     connectionLost;
        private DateTime reconnectTimeUtc = DateTime.MinValue;
        private DateTime lastSaveUtc = DateTime.MinValue, lastDashUtc = DateTime.MinValue;

        // ---------------------------------------------------------------- backtest evaluation-attempt simulation
        private int attempts = 1, passes, fails;
        private DateTime attemptStartDay = DateTime.MinValue;
        private readonly List<int> daysToPass = new List<int>();
        private bool pendingAttemptReset;

        // ---------------------------------------------------------------- dashboard
        private enum DashColor { Green, Yellow, Red, Neutral, Header }
        private class DashRow { public string Label; public string Value; public DashColor Color; }
        private volatile List<DashRow> dashRows = new List<DashRow>();
        private string blockReason = "-";
        private string lastSignalText = "-";
        private SharpDX.Direct2D1.SolidColorBrush dxBg, dxGreen, dxYellow, dxRed, dxText, dxHeader, dxBorder;

        // ---------------------------------------------------------------- chart buttons
        private Chart chartWindow;
        private System.Windows.Controls.Button btnFlatten, btnPause;

        // ---------------------------------------------------------------- parsed config
        private List<KeyValuePair<double, double>> scalingTiers = new List<KeyValuePair<double, double>>();
        private List<int> dailyNewsTimes = new List<int>();
        private List<DateTime> datedNewsTimes = new List<DateTime>();

        // =============================================================================================
        //  LIFECYCLE
        // =============================================================================================
        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "Prop-firm evaluation strategy: trailing-drawdown-aware risk engine, multi-confluence "
                            + "trend/structure/VWAP entries, PA scaling, safety locks and dashboard.";
                Name = "PropGuardianEA";
                Calculate = Calculate.OnPriceChange;          // real-time drawdown monitoring
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 120;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 1;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;   // on any order error: cancel + flatten + stop
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 210;
                IsInstantiatedOnEachOptimizationIteration = true;
                IsAdoptAccountPositionAware = true;          // enables "Adopt account position" for restart recovery
                ConnectionLossHandling = ConnectionLossHandling.KeepRunning;

                // --- 01 Account rules
                StartingBalance = 25000;
                ProfitTarget = 1500;
                MaxDrawdown = 1000;
                MaxMiniContracts = 4;
                MaxMicroContracts = 40;
                MinTradingDays = 1;
                Phase = PropGuardian.AccountPhase.Evaluation;
                ContractType = PropGuardian.ContractClass.Auto;

                // --- 02 Drawdown methodology (Apex-style defaults, all configurable)
                TrailMode = PropGuardian.DrawdownTrailMode.IntradayRealTime;
                HwmIncludesUnrealized = true;
                BreachOnOpenEquity = true;
                LockMode = PropGuardian.TrailLockMode.LockAtStartPlusOffset;
                TrailLockOffset = 100;
                HighWaterMarkOverride = 0;
                ThresholdOverride = 0;
                UseAccountValuesInRealtime = true;

                // --- 03 Risk management
                RiskPerTradeDollars = 120;
                RiskPctOfCushion = 15;
                SafetyBuffer = 200;
                EmergencyFlattenBuffer = 75;
                DailyLossLimit = 300;
                DailyProfitCap = 0;
                MaxConsecutiveLosses = 3;
                MaxTradesPerDay = 4;
                MinBarsBetweenTrades = 3;
                CooldownBarsAfterLoss = 6;
                CommissionPerContractRT = 1.0;
                SlippageTicksForSizing = 1;
                TargetBuffer = 25;
                CloseTradeAtTarget = true;

                // --- 04 Trade management
                RewardRiskRatio = 2.0;
                StopBufferTicks = 2;
                MinStopAtr = 0.5;
                MaxStopAtr = 2.5;
                UseBreakeven = true;
                BreakevenTriggerR = 1.0;
                BreakevenOffsetTicks = 2;
                UseTrailingStop = true;
                TrailStartR = 1.5;
                TrailAtrMultiple = 1.5;
                UseDrawdownAwareStop = true;
                MinStopDistanceTicks = 2;

                // --- 05 Strategy
                EmaFastPeriod = 50;
                EmaSlowPeriod = 200;
                RsiPeriod = 14;
                RsiLongMin = 50; RsiLongMax = 70;
                RsiShortMin = 30; RsiShortMax = 50;
                AtrPeriod = 14;
                AdxPeriod = 14;
                MinAdx = 18;
                ChopLookback = 30;
                MaxEmaCrosses = 3;
                MinAtrTicks = 4;
                VolumePeriod = 20;
                MinRelativeVolume = 0.7;
                BreakoutVolumeMult = 1.2;
                SwingStrength = 3;
                LevelLookbackBars = 120;
                BreakoutLookbackBars = 10;
                RetestToleranceTicks = 4;
                BreakBufferTicks = 1;
                SweepMinTicks = 2;
                MinRoomR = 1.0;
                EnableBreakoutRetest = true;
                EnableLiquiditySweep = true;
                RequireVwapAlignment = true;

                // --- 06 Sessions & news
                TradingTimeZoneId = "Eastern Standard Time";
                Window1Start = 935; Window1End = 1130;
                Window2Start = 1330; Window2End = 1545;
                FlattenTime = 1555;
                NewsTimesDaily = "0830,1000";
                NewsDateTimes = "";
                NewsMinutesBefore = 10;
                NewsMinutesAfter = 15;
                FlattenBeforeNews = true;

                // --- 07 Scaling (PA)
                EnableScaling = true;
                ScalingTiers = "0:2,500:3,1000:4";
                ScaleUpMinCushionPct = 80;
                ReduceRiskBelowCushionPct = 60;
                ReducedRiskFactor = 0.5;
                LossStreakRiskFactor = 0.75;
                PaHalfContractsUntilLocked = true;

                // --- 08 Safety
                EmergencyStop = false;
                OnlyOnePositionPerAccount = true;
                FlattenAccountOnBreach = true;
                ReconnectGraceSeconds = 60;
                ResetPersistedState = false;
                StateKey = "default";
                SimulateEvaluationResets = true;

                // --- 09 Display
                ShowDashboard = true;
                ShowChartButtons = true;
                ShowSignalMarkers = true;
                DashboardFontSize = 12;
                VerboseLogging = true;
            }
            else if (State == State.Configure)
            {
                ClampInputs();
                ParseConfig();
            }
            else if (State == State.DataLoaded)
            {
                emaFast    = EMA(EmaFastPeriod);
                emaSlow    = EMA(EmaSlowPeriod);
                rsi        = RSI(RsiPeriod, 3);
                atr        = ATR(AtrPeriod);
                adx        = ADX(AdxPeriod);
                volSma     = SMA(Volume, VolumePeriod);
                volSmaLong = SMA(Volume, VolumePeriod * 5);
                sessionIterator = new SessionIterator(Bars);
                try { tradingTz = TimeZoneInfo.FindSystemTimeZoneById(TradingTimeZoneId); }
                catch { tradingTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); Log("Unknown time zone id, using Eastern."); }

                if (ShowDashboard) { AddChartIndicator(emaFast); AddChartIndicator(emaSlow); }

                evalBase = StartingBalance;
                hwm = StartingBalance;
                threshold = StartingBalance - MaxDrawdown;
                closedBalance = openEquity = dayStartEquity = StartingBalance;
                cushion = MaxDrawdown;
            }
            else if (State == State.Historical)
            {
                if (ChartControl != null && ShowChartButtons)
                    ChartControl.Dispatcher.InvokeAsync(CreateChartButtons);
            }
            else if (State == State.Transition)
            {
                // Historical simulation is finished; report it before switching to the live context.
                PrintAttemptSummary("HISTORICAL");
            }
            else if (State == State.Realtime)
            {
                // Live initialisation runs on the first real-time OnBarUpdate, where bar data is safely accessible.
                isLiveContext = true;
                liveInitPending = true;
            }
            else if (State == State.Terminated)
            {
                if (isLiveContext) SaveState(true);
                else PrintAttemptSummary("BACKTEST");
                if (ChartControl != null)
                    ChartControl.Dispatcher.InvokeAsync(RemoveChartButtons);
                DisposeDxResources();
            }
        }

        // =============================================================================================
        //  MAIN LOOP
        // =============================================================================================
        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || CurrentBar < 2) return;
            if (liveInitPending) { liveInitPending = false; InitializeLiveContext(); }

            // "closedMode": every call sees a completed bar at index 0 (OnBarClose, or historical w/o tick replay).
            bool closedMode = Calculate == Calculate.OnBarClose || (State == State.Historical && !Bars.IsTickReplay);
            bool newBar = closedMode || IsFirstTickOfBar;
            int  o = closedMode ? 0 : 1;   // bars-ago index of the most recently CLOSED bar

            if (newBar)
            {
                if (closedMode)
                {
                    if (Bars.IsFirstBarOfSession) RollSession();
                    ProcessClosedBar(0);
                }
                else
                {
                    ProcessClosedBar(1);                       // finish the bar that just closed (old session)
                    if (Bars.IsFirstBarOfSession) RollSession();
                }
            }

            UpdateRiskEngine(closedMode);
            SyncProtectiveOrders();
            ManageOpenPosition(closedMode);
            EnforceTimeAndNewsExits();

            if (newBar) EvaluateEntry(o);

            if (isLiveContext && (DateTime.UtcNow - lastSaveUtc).TotalSeconds >= 5) SaveState(false);
            BuildDashboard(closedMode);
        }

        // =============================================================================================
        //  1. RISK ENGINE
        // =============================================================================================
        private bool UseLiveAccount() { return isLiveContext && UseAccountValuesInRealtime && Account != null; }

        private double StrategyCumProfit() { return SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit; }

        private double GetClosedBalance()
        {
            if (UseLiveAccount())
            {
                double cash = Account.Get(AccountItem.CashValue, Currency.UsDollar);
                if (cash > 0) return cash;
            }
            if (isLiveContext) return liveBaseBalance + (StrategyCumProfit() - realizedAtRealtimeStart);
            return StartingBalance + StrategyCumProfit();
        }

        private double PointValue { get { return Instrument.MasterInstrument.PointValue; } }

        /// <summary>Unrealized P&L now / best case / worst case for the current update.</summary>
        private void GetUnrealized(bool closedMode, out double now, out double best, out double worst)
        {
            now = best = worst = 0;
            if (UseLiveAccount())
            {
                // Account-wide unrealized (covers every instrument on the account, including manual trades).
                now = best = worst = Account.Get(AccountItem.UnrealizedProfitLoss, Currency.UsDollar);
                return;
            }
            if (Position.MarketPosition == MarketPosition.Flat) return;
            now = Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, Close[0]);
            if (closedMode)
            {
                // Bar-level backtest: we do not know the intrabar path. Assume the WORST order for a trailing
                // drawdown: the favourable extreme printed first (raising the HWM) and then the adverse extreme.
                bool isLong = Position.MarketPosition == MarketPosition.Long;
                best  = Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, isLong ? High[0] : Low[0]);
                worst = Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, isLong ? Low[0] : High[0]);
            }
            else { best = worst = now; }
        }

        private void UpdateRiskEngine(bool closedMode)
        {
            closedBalance = GetClosedBalance();
            double unrNow, unrBest, unrWorst;
            GetUnrealized(closedMode, out unrNow, out unrBest, out unrWorst);
            openEquity = closedBalance + unrNow;

            // --- High-water mark
            if (TrailMode == PropGuardian.DrawdownTrailMode.IntradayRealTime)
            {
                double candidate = HwmIncludesUnrealized ? closedBalance + unrBest : closedBalance;
                if (closedMode && HwmIncludesUnrealized) candidate = Math.Max(candidate, PeakOfTradesClosedThisBar());
                if (candidate > hwm) hwm = candidate;
            }
            RecomputeThreshold();

            double basisNow   = BreachOnOpenEquity ? openEquity : closedBalance;
            double basisWorst = BreachOnOpenEquity ? closedBalance + unrWorst : closedBalance;
            cushion  = basisNow - threshold;
            dailyPnL = openEquity - dayStartEquity;
            double worstDaily = closedBalance + unrWorst - dayStartEquity;

            if (accountFailed) { if (!IsFlat()) FlattenAll("Account failed - flatten"); return; }

            // --- Breach (account failure). With correct settings the locks below should prevent ever getting here.
            if (basisWorst <= threshold + 1e-6)
            {
                accountFailed = true;
                Log(string.Format("!!! DRAWDOWN THRESHOLD BREACHED  equity={0:C} threshold={1:C}", basisWorst, threshold));
                FlattenAll("Threshold breach");
                if (isLiveContext && FlattenAccountOnBreach) FlattenEntireAccount();
                RecordAttemptEnd(false);
                SaveState(true);
                return;
            }

            // --- Emergency protection: cushion almost gone -> flatten now, lock the day.
            if (!IsFlat() && (basisWorst - threshold) <= EmergencyFlattenBuffer)
            {
                FlattenAll(string.Format("EMERGENCY: cushion {0:C} <= {1:C}", basisWorst - threshold, EmergencyFlattenBuffer));
                LockDay("Emergency buffer reached");
            }

            // --- Daily loss limit (open + closed P&L since session start)
            if (DailyLossLimit > 0 && !dailyLocked && worstDaily <= -DailyLossLimit)
            {
                FlattenAll("Daily loss limit");
                LockDay(string.Format("Daily loss limit {0:C}", DailyLossLimit));
            }

            // --- Optional daily profit cap (consistency rules / give-back protection)
            if (DailyProfitCap > 0 && !dailyLocked && dailyPnL >= DailyProfitCap)
            {
                FlattenAll("Daily profit cap");
                LockDay(string.Format("Daily profit cap {0:C}", DailyProfitCap));
            }

            // --- Profit target lock (evaluation only)
            if (Phase == PropGuardian.AccountPhase.Evaluation && !targetReached)
            {
                double goal = evalBase + ProfitTarget + TargetBuffer;
                if (closedBalance >= goal && IsFlat())
                {
                    targetReached = true;
                    Log(string.Format("*** PROFIT TARGET REACHED  balance={0:C}  trading days={1}  (min {2})",
                        closedBalance, tradingDaysCount, MinTradingDays));
                    RecordAttemptEnd(true);
                    SaveState(true);
                }
                else if (CloseTradeAtTarget && openEquity >= goal && !IsFlat())
                    FlattenAll("Profit target reached in open equity - banking it");
            }
        }

        /// <summary>In bar-level backtests a trade can open and close inside one bar update; include its intrabar peak.</summary>
        private double PeakOfTradesClosedThisBar()
        {
            double peak = double.MinValue;
            int n = SystemPerformance.AllTrades.Count;
            for (int i = n - 1; i >= 0 && i >= n - 3; i--)
            {
                Trade t = SystemPerformance.AllTrades[i];
                if (t.Exit.Time < Time[0].AddSeconds(-BarsPeriodSeconds())) break;
                bool isLong = t.Entry.MarketPosition == MarketPosition.Long;
                double bestPx = isLong ? Math.Max(High[0], t.Exit.Price) : Math.Min(Low[0], t.Exit.Price);
                double move = (isLong ? bestPx - t.Entry.Price : t.Entry.Price - bestPx) * t.Quantity * PointValue;
                double before = closedBalance - SumProfitFrom(i);
                peak = Math.Max(peak, before + move);
            }
            return peak;
        }

        private double SumProfitFrom(int idx)
        {
            double s = 0;
            for (int i = idx; i < SystemPerformance.AllTrades.Count; i++) s += SystemPerformance.AllTrades[i].ProfitCurrency;
            return s;
        }

        private int BarsPeriodSeconds()
        {
            switch (BarsPeriod.BarsPeriodType)
            {
                case BarsPeriodType.Minute: return BarsPeriod.Value * 60;
                case BarsPeriodType.Second: return BarsPeriod.Value;
                case BarsPeriodType.Day:    return 86400;
                default:                    return 3600;
            }
        }

        private void RecomputeThreshold()
        {
            if (TrailMode == PropGuardian.DrawdownTrailMode.Static)
            {
                threshold = Math.Max(threshold, evalBase - MaxDrawdown);
                return;
            }
            double lockLevel = evalBase + TrailLockOffset;
            if (thresholdLocked) { threshold = Math.Max(threshold, lockLevel); return; }

            double t = hwm - MaxDrawdown;
            if (LockMode == PropGuardian.TrailLockMode.LockAtStartPlusOffset && t >= lockLevel)
            {
                thresholdLocked = true;
                t = lockLevel;
                Log(string.Format("Trailing threshold LOCKED at {0:C} (stops trailing).", lockLevel));
            }
            threshold = Math.Max(threshold, t);   // a trailing threshold never moves down
        }

        private void LockDay(string reason)
        {
            if (dailyLocked) return;
            dailyLocked = true;
            dailyLockReason = reason;
            Log("DAY LOCKED: " + reason);
            SaveState(true);
        }

        // =============================================================================================
        //  SESSION ROLL (new trading day)
        // =============================================================================================
        private void RollSession()
        {
            sessionIterator.GetNextSession(Time[0], true);
            DateTime newDay = sessionIterator.ActualTradingDayExchange;
            if (newDay == tradingDay) return;

            // End-of-day trailing: HWM is taken from the closing balance of the session that just ended.
            if (TrailMode == PropGuardian.DrawdownTrailMode.EndOfDay && tradingDay != DateTime.MinValue)
            {
                double eod = HwmIncludesUnrealized ? openEquity : closedBalance;
                if (eod > hwm) hwm = eod;
                RecomputeThreshold();
            }

            if (VerboseLogging && tradingDay != DateTime.MinValue)
                Log(string.Format("Day {0:yyyy-MM-dd} closed: P&L {1:C}  trades {2}  W/L {3}/{4}  cushion {5:C}",
                    tradingDay, dailyPnL, dailyTrades, dailyWins, dailyLosses, cushion));

            tradingDay = newDay;
            dayStartEquity = openEquity;
            dailyPnL = 0;
            dailyTrades = dailyWins = dailyLosses = 0;
            consecutiveLosses = 0;          // loss streak lock is per day
            dailyLocked = false;
            dailyLockReason = "";

            // previous-day levels
            if (curDayHigh > double.MinValue) { priorDayHigh = curDayHigh; priorDayLow = curDayLow; }
            curDayHigh = double.MinValue; curDayLow = double.MaxValue;
            vwapPV = vwapVol = 0;

            if (pendingAttemptReset && IsFlat()) StartNewAttempt();
            if (attemptStartDay == DateTime.MinValue) attemptStartDay = newDay;
            if (isLiveContext) SaveState(true);
        }

        // =============================================================================================
        //  CLOSED-BAR PROCESSING: VWAP, day range, swing points
        // =============================================================================================
        private void ProcessClosedBar(int o)
        {
            int barIdx = CurrentBar - o;
            if (barIdx <= lastProcessedBar) return;
            lastProcessedBar = barIdx;

            double typical = (High[o] + Low[o] + Close[o]) / 3.0;
            vwapPV  += typical * Volume[o];
            vwapVol += Volume[o];
            lastClosedVwap = vwapVol > 0 ? vwapPV / vwapVol : Close[o];

            curDayHigh = Math.Max(curDayHigh, High[o]);
            curDayLow  = Math.Min(curDayLow,  Low[o]);

            // Swing pivot confirmed SwingStrength bars after it prints (no repainting).
            int s = SwingStrength, p = o + s;
            if (CurrentBar - o < 2 * s) return;
            bool isHigh = true, isLow = true;
            for (int k = 1; k <= s; k++)
            {
                if (High[p] <= High[p - k] || High[p] < High[p + k]) isHigh = false;
                if (Low[p]  >= Low[p - k]  || Low[p]  > Low[p + k])  isLow  = false;
            }
            if (isHigh) AddSwing(swingHighs, CurrentBar - p, High[p]);
            if (isLow)  AddSwing(swingLows,  CurrentBar - p, Low[p]);
        }

        private void AddSwing(List<SwingPoint> list, int bar, double price)
        {
            list.Add(new SwingPoint { Bar = bar, Price = price });
            while (list.Count > 40) list.RemoveAt(0);
        }

        // =============================================================================================
        //  3. SIGNAL ENGINE
        // =============================================================================================
        private void EvaluateEntry(int o)
        {
            if (CurrentBar < BarsRequiredToTrade + o + 5) return;
            if (lastSignalBar == CurrentBar) return;      // one evaluation per bar (duplicate prevention)

            int dir; double stopPrice; string setup; int score;
            if (!FindSetup(o, out dir, out stopPrice, out setup, out score)) return;
            lastSignalBar = CurrentBar;
            lastSignalText = string.Format("{0} {1} score {2} @ {3:HH:mm}", dir > 0 ? "LONG" : "SHORT", setup, score, Time[o]);

            string reason;
            if (!CanOpenNewTrade(out reason)) { blockReason = reason; Log("Signal blocked: " + lastSignalText + " | " + reason); return; }

            double entryRef = Close[0];
            double stopDist = dir > 0 ? entryRef - stopPrice : stopPrice - entryRef;
            if (stopDist < MinStopDistanceTicks * TickSize) { blockReason = "Stop too close to price"; return; }

            double riskDollars; string sizeNote;
            int qty = ComputeQuantity(stopDist, out riskDollars, out sizeNote);
            if (qty < 1) { blockReason = "Size=0: " + sizeNote; Log("Signal skipped: " + blockReason); return; }

            // Final hard check: the worst-case loss of this trade must leave the safety buffer intact.
            if (cushion - riskDollars < SafetyBuffer)
            { blockReason = string.Format("Trade risk {0:C} would breach safety buffer", riskDollars); Log(blockReason); return; }

            pendingStopPrice = Instrument.MasterInstrument.RoundToTickSize(stopPrice);
            pendingRR = RewardRiskRatio;
            entryCounted = false;
            blockReason = "-";

            Log(string.Format("ENTRY {0} {1} x{2}  ref {3}  stop {4}  risk {5:C}  [{6}]",
                dir > 0 ? "LONG" : "SHORT", Instrument.FullName, qty, entryRef, pendingStopPrice, riskDollars, sizeNote));

            if (ShowSignalMarkers)
            {
                if (dir > 0) Draw.ArrowUp(this, "PGsig" + CurrentBar, false, o, Low[o] - 2 * TickSize, Brushes.LimeGreen);
                else         Draw.ArrowDown(this, "PGsig" + CurrentBar, false, o, High[o] + 2 * TickSize, Brushes.Red);
            }

            lastEntryBar = CurrentBar;
            entryOrder = dir > 0 ? EnterLong(qty, SIG_LONG) : EnterShort(qty, SIG_SHORT);
        }

        /// <summary>
        /// Multi-confluence setup detection on the closed bar at index o. All MANDATORY filters must pass, then
        /// at least one SETUP (breakout-retest or liquidity sweep) with price-action confirmation.
        /// </summary>
        private bool FindSetup(int o, out int dir, out double stopPrice, out string setup, out int score)
        {
            dir = 0; stopPrice = 0; setup = ""; score = 0;
            double a = atr[o];
            if (a <= 0 || double.IsNaN(lastClosedVwap)) return false;

            // --- Regime filters (shared): avoid chop and dead / low-volume markets
            if (adx[o] < MinAdx) return false;
            if (a < MinAtrTicks * TickSize) return false;
            if (CountEmaCrosses(o, ChopLookback) > MaxEmaCrosses) return false;
            if (volSmaLong[o] > 0 && volSma[o] < MinRelativeVolume * volSmaLong[o]) return false;

            for (int d = 1; d >= -1; d -= 2)
            {
                bool L = d > 0;
                // --- MANDATORY 1: trend (EMA stack + slope + price side of EMA200)
                bool trend = L ? (Close[o] > emaSlow[o] && emaFast[o] > emaSlow[o] && emaFast[o] > emaFast[o + 3])
                               : (Close[o] < emaSlow[o] && emaFast[o] < emaSlow[o] && emaFast[o] < emaFast[o + 3]);
                if (!trend) continue;
                // --- MANDATORY 2: VWAP side
                if (RequireVwapAlignment && (L ? Close[o] <= lastClosedVwap : Close[o] >= lastClosedVwap)) continue;
                // --- MANDATORY 3: market structure
                if (StructureBias() != d) continue;
                // --- MANDATORY 4: RSI momentum zone (trend momentum, not exhausted)
                double r = rsi[o];
                if (L ? (r < RsiLongMin || r > RsiLongMax) : (r < RsiShortMin || r > RsiShortMax)) continue;
                // --- MANDATORY 5: price-action confirmation candle
                if (!PriceActionConfirms(o, d)) continue;

                int sc = 5;
                double stop; string name;
                if (EnableBreakoutRetest && BreakoutRetest(o, d, out stop)) { name = "Breakout-Retest"; sc++; }
                else if (EnableLiquiditySweep && LiquiditySweep(o, d, out stop)) { name = "Liquidity-Sweep"; sc++; }
                else continue;

                // --- Stop sanity: widen tiny stops to MinStopAtr, refuse very wide ones (high-risk entry)
                double entry = Close[o];
                double dist = L ? entry - stop : stop - entry;
                if (dist < MinStopAtr * a) { stop = L ? entry - MinStopAtr * a : entry + MinStopAtr * a; dist = MinStopAtr * a; }
                if (dist > MaxStopAtr * a) continue;

                // --- Room to the next opposing S/R level must be at least MinRoomR * risk
                double opp = NearestOpposingLevel(entry, d);
                if (!double.IsNaN(opp) && Math.Abs(opp - entry) < MinRoomR * dist) continue;
                sc++;

                dir = d; stopPrice = stop; setup = name; score = sc;
                return true;
            }
            return false;
        }

        private int CountEmaCrosses(int o, int lookback)
        {
            int crosses = 0;
            int max = Math.Min(lookback, CurrentBar - o - 1);
            for (int i = o; i < o + max; i++)
                if ((Close[i] - emaFast[i]) * (Close[i + 1] - emaFast[i + 1]) < 0) crosses++;
            return crosses;
        }

        /// <summary>+1 = HH & HL, -1 = LH & LL, 0 = no clear structure.</summary>
        private int StructureBias()
        {
            if (swingHighs.Count < 2 || swingLows.Count < 2) return 0;
            SwingPoint h1 = swingHighs[swingHighs.Count - 1], h0 = swingHighs[swingHighs.Count - 2];
            SwingPoint l1 = swingLows[swingLows.Count - 1],  l0 = swingLows[swingLows.Count - 2];
            if (h1.Price > h0.Price && l1.Price > l0.Price) return 1;
            if (h1.Price < h0.Price && l1.Price < l0.Price) return -1;
            return 0;
        }

        private bool PriceActionConfirms(int o, int d)
        {
            double range = High[o] - Low[o];
            if (range <= 0) return false;
            double body = Math.Abs(Close[o] - Open[o]);
            if (d > 0)
            {
                bool strongClose = Close[o] > Open[o] && (Close[o] - Low[o]) / range >= 0.6;
                bool engulf = Close[o] > Open[o] && Close[o + 1] < Open[o + 1] && Close[o] >= Open[o + 1] && Open[o] <= Close[o + 1];
                bool pin = (Math.Min(Open[o], Close[o]) - Low[o]) >= 2 * body && (Close[o] - Low[o]) / range >= 0.5;
                return strongClose || engulf || pin;
            }
            else
            {
                bool strongClose = Close[o] < Open[o] && (High[o] - Close[o]) / range >= 0.6;
                bool engulf = Close[o] < Open[o] && Close[o + 1] > Open[o + 1] && Close[o] <= Open[o + 1] && Open[o] >= Close[o + 1];
                bool pin = (High[o] - Math.Max(Open[o], Close[o])) >= 2 * body && (High[o] - Close[o]) / range >= 0.5;
                return strongClose || engulf || pin;
            }
        }

        /// <summary>Candidate S/R levels: confirmed swings in lookback + prior-day high/low.</summary>
        private List<double> Levels(bool resistance, int beforeBar)
        {
            var res = new List<double>();
            var src = resistance ? swingHighs : swingLows;
            foreach (var sp in src)
                if (sp.Bar < beforeBar && CurrentBar - sp.Bar <= LevelLookbackBars) res.Add(sp.Price);
            double pd = resistance ? priorDayHigh : priorDayLow;
            if (!double.IsNaN(pd)) res.Add(pd);
            return res;
        }

        /// <summary>
        /// Breakout & retest: a resistance (support) level was broken by a CLOSE beyond it on above-average
        /// volume within BreakoutLookbackBars, price held beyond the level, and the signal bar retested it and
        /// closed back on the breakout side.
        /// </summary>
        private bool BreakoutRetest(int o, int d, out double stop)
        {
            stop = 0;
            double tol = RetestToleranceTicks * TickSize, buf = BreakBufferTicks * TickSize;
            int maxK = Math.Min(BreakoutLookbackBars, CurrentBar - o - 2);
            for (int k = o + 1; k <= o + maxK; k++)        // k = bars-ago of breakout bar
            {
                int breakoutBarIdx = CurrentBar - k;
                foreach (double lvl in Levels(d > 0, breakoutBarIdx))
                {
                    bool broke = d > 0 ? (Close[k] > lvl + buf && Close[k + 1] <= lvl)
                                       : (Close[k] < lvl - buf && Close[k + 1] >= lvl);
                    if (!broke || Volume[k] < BreakoutVolumeMult * volSma[k]) continue;

                    bool held = true; double extreme = d > 0 ? double.MaxValue : double.MinValue;
                    for (int j = o; j < k; j++)
                    {
                        if (d > 0 && Close[j] < lvl - tol) { held = false; break; }
                        if (d < 0 && Close[j] > lvl + tol) { held = false; break; }
                        extreme = d > 0 ? Math.Min(extreme, Low[j]) : Math.Max(extreme, High[j]);
                    }
                    if (!held) continue;

                    bool retest = d > 0 ? (Low[o] <= lvl + tol && Close[o] > lvl) : (High[o] >= lvl - tol && Close[o] < lvl);
                    if (!retest) continue;

                    stop = d > 0 ? Math.Min(extreme, lvl) - StopBufferTicks * TickSize
                                 : Math.Max(extreme, lvl) + StopBufferTicks * TickSize;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Liquidity sweep: the signal bar ran stops beyond a prior swing low (high) / prior-day level by at
        /// least SweepMinTicks, then closed back inside - a with-trend stop-hunt reversal.
        /// </summary>
        private bool LiquiditySweep(int o, int d, out double stop)
        {
            stop = 0;
            double minPen = SweepMinTicks * TickSize;
            foreach (double lvl in Levels(d < 0, CurrentBar - o - SwingStrength))
            {
                bool swept = d > 0 ? (Low[o] < lvl - minPen && Close[o] > lvl) : (High[o] > lvl + minPen && Close[o] < lvl);
                if (!swept) continue;
                // the sweep wick must be the extreme of the recent bars (a genuine run on liquidity)
                bool extreme = true;
                for (int j = o + 1; j <= o + 5 && j < CurrentBar; j++)
                    if (d > 0 ? Low[j] <= Low[o] : High[j] >= High[o]) { extreme = false; break; }
                if (!extreme) continue;
                stop = d > 0 ? Low[o] - StopBufferTicks * TickSize : High[o] + StopBufferTicks * TickSize;
                return true;
            }
            return false;
        }

        private double NearestOpposingLevel(double entry, int d)
        {
            double best = double.NaN;
            foreach (double lvl in Levels(d > 0, CurrentBar + 1))
            {
                if (d > 0 && lvl > entry + 2 * TickSize && (double.IsNaN(best) || lvl < best)) best = lvl;
                if (d < 0 && lvl < entry - 2 * TickSize && (double.IsNaN(best) || lvl > best)) best = lvl;
            }
            return best;
        }

        // =============================================================================================
        //  ENTRY PERMISSION GATE  (every lock in one place)
        // =============================================================================================
        private bool CanOpenNewTrade(out string reason)
        {
            reason = "";
            if (EmergencyStop || manualHalt)          { reason = "Manual emergency stop active"; return false; }
            if (accountFailed)                        { reason = "Account failed (threshold breached)"; return false; }
            if (pendingAttemptReset)                  { reason = "Waiting for next attempt (backtest)"; return false; }
            if (targetReached && Phase == PropGuardian.AccountPhase.Evaluation) { reason = "Profit target reached - trading disabled"; return false; }
            if (dailyLocked)                          { reason = "Day locked: " + dailyLockReason; return false; }
            if (MaxConsecutiveLosses > 0 && consecutiveLosses >= MaxConsecutiveLosses) { reason = "Max consecutive losses"; return false; }
            if (MaxTradesPerDay > 0 && dailyTrades >= MaxTradesPerDay) { reason = "Max trades per day"; return false; }
            if (!IsFlat())                            { reason = "Position already open"; return false; }
            if (entryOrder != null)                   { reason = "Entry order pending"; return false; }
            if (CurrentBar - lastEntryBar < MinBarsBetweenTrades || CurrentBar - lastExitBar < MinBarsBetweenTrades) { reason = "Min bars between trades"; return false; }
            if (CurrentBar - lastLossBar < CooldownBarsAfterLoss) { reason = "Cool-down after loss"; return false; }
            if (!InTradingWindow(Time[0]))            { reason = "Outside trading session"; return false; }
            if (InNewsBlackout(Time[0]))              { reason = "News blackout"; return false; }
            if (cushion - SafetyBuffer <= 0)          { reason = string.Format("Cushion {0:C} <= safety buffer", cushion); return false; }
            if (DailyLossLimit > 0 && DailyLossLimit + dailyPnL <= 0) { reason = "Daily loss budget used"; return false; }

            if (isLiveContext)
            {
                if (connectionLost)                   { reason = "Connection lost"; return false; }
                if ((DateTime.UtcNow - reconnectTimeUtc).TotalSeconds < ReconnectGraceSeconds) { reason = "Reconnect grace period"; return false; }
                if (recoveryProtectionNeeded)         { reason = "Recovering adopted position"; return false; }
                double usedMiniEq; bool otherOpen, sameOpen;
                AccountExposure(out usedMiniEq, out otherOpen, out sameOpen);
                if (sameOpen)                         { reason = "Account already holds this instrument (duplicate prevention)"; return false; }
                if (OnlyOnePositionPerAccount && otherOpen) { reason = "Another instrument is open on this account"; return false; }
                if (usedMiniEq >= MaxMiniContracts - 1e-9) { reason = "Account contract limit in use"; return false; }
            }
            return true;
        }

        // =============================================================================================
        //  2. POSITION SIZING + SCALING
        // =============================================================================================
        private bool IsMicro()
        {
            if (ContractType == PropGuardian.ContractClass.Micro) return true;
            if (ContractType == PropGuardian.ContractClass.Mini) return false;
            return MicroRoots.Contains(Instrument.MasterInstrument.Name);
        }

        private static bool IsMicroInstrument(Instrument inst) { return inst != null && MicroRoots.Contains(inst.MasterInstrument.Name); }

        /// <summary>Contract cap for this instrument from firm limits, scaling tiers, PA rules and account usage.</summary>
        private int MaxContractsAllowed(out string note)
        {
            bool micro = IsMicro();
            double factor = micro ? MICRO_PER_MINI : 1.0;
            int firmCap = micro ? Math.Min(MaxMicroContracts, FIRM_MAX_MICRO) : Math.Min(MaxMiniContracts, FIRM_MAX_MINI);
            int cap = firmCap;
            note = "firm " + firmCap;

            if (EnableScaling && scalingTiers.Count > 0)
            {
                double profit = closedBalance - evalBase;
                double cushionPct = 100.0 * cushion / MaxDrawdown;
                double tierMini = scalingTiers[0].Value;
                for (int i = 0; i < scalingTiers.Count; i++)
                {
                    if (profit < scalingTiers[i].Key) break;
                    // Scale UP only when conditions permit: healthy cushion and no active loss streak.
                    if (i > 0 && (cushionPct < ScaleUpMinCushionPct || consecutiveLosses > 0)) break;
                    tierMini = scalingTiers[i].Value;
                }
                int tierCap = (int)Math.Floor(tierMini * factor);
                if (tierCap < cap) { cap = tierCap; note = "tier " + tierCap; }
            }

            if (Phase == PropGuardian.AccountPhase.PerformanceAccount && PaHalfContractsUntilLocked && !thresholdLocked)
            {
                int half = Math.Max(1, firmCap / 2);
                if (half < cap) { cap = half; note = "PA half-size " + half; }
            }

            if (isLiveContext)
            {
                double usedMiniEq; bool o1, o2;
                AccountExposure(out usedMiniEq, out o1, out o2);
                int remaining = (int)Math.Floor((Math.Min(MaxMiniContracts, FIRM_MAX_MINI) - usedMiniEq) * factor + 1e-9);
                if (remaining < cap) { cap = Math.Max(0, remaining); note = "account remaining " + cap; }
            }
            return cap;
        }

        private int ComputeQuantity(double stopDistPoints, out double riskDollars, out string note)
        {
            riskDollars = 0;
            double perContract = (stopDistPoints + SlippageTicksForSizing * TickSize) * PointValue + CommissionPerContractRT;
            if (perContract <= 0) { note = "invalid risk per contract"; return 0; }

            double budget = RiskPerTradeDollars;
            if (RiskPctOfCushion > 0) budget = Math.Min(budget, cushion * RiskPctOfCushion / 100.0);

            // Reduce exposure as drawdown grows and during losing streaks.
            double cushionPct = 100.0 * cushion / MaxDrawdown;
            if (cushionPct < ReduceRiskBelowCushionPct) budget *= ReducedRiskFactor;
            if (consecutiveLosses > 0) budget *= Math.Pow(LossStreakRiskFactor, consecutiveLosses);

            // Never risk more than what is left above the safety buffer, or the remaining daily loss budget.
            budget = Math.Min(budget, cushion - SafetyBuffer);
            if (DailyLossLimit > 0) budget = Math.Min(budget, DailyLossLimit + dailyPnL);

            string capNote;
            int cap = MaxContractsAllowed(out capNote);
            int qty = budget > 0 ? (int)Math.Floor(budget / perContract) : 0;
            qty = Math.Max(0, Math.Min(qty, cap));
            riskDollars = qty * perContract;
            note = string.Format("budget {0:C}, {1:C}/ct, cap {2} ({3})", budget, perContract, cap, capNote);
            return qty;
        }

        /// <summary>Account-wide exposure in mini-equivalents (live only).</summary>
        private void AccountExposure(out double usedMiniEq, out bool otherInstrumentOpen, out bool sameInstrumentForeign)
        {
            usedMiniEq = 0; otherInstrumentOpen = false; sameInstrumentForeign = false;
            if (Account == null) return;
            lock (Account.Positions)
            {
                foreach (Position p in Account.Positions)
                {
                    if (p.MarketPosition == MarketPosition.Flat || p.Quantity == 0) continue;
                    usedMiniEq += IsMicroInstrument(p.Instrument) ? p.Quantity / MICRO_PER_MINI : p.Quantity;
                    if (p.Instrument.FullName == Instrument.FullName)
                    { if (IsFlat()) sameInstrumentForeign = true; }   // position exists but not owned by this strategy
                    else otherInstrumentOpen = true;
                }
            }
        }

        // =============================================================================================
        //  4. TRADE MANAGEMENT
        // =============================================================================================
        private bool IsFlat() { return Position.MarketPosition == MarketPosition.Flat; }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (order.Name == SIG_LONG || order.Name == SIG_SHORT) entryOrder = order;
            else if (order.Name == SIG_STOP || order.Name == SIG_RECOVERY_STOP) stopOrder = order;
            else if (order.Name == SIG_TARGET || order.Name == SIG_RECOVERY_TARGET) targetOrder = order;

            bool done = orderState == OrderState.Filled || orderState == OrderState.Cancelled || orderState == OrderState.Rejected;
            if (orderState == OrderState.Rejected)
            {
                Log(string.Format("ORDER REJECTED {0}: {1} {2}", order.Name, error, comment));
                flattenPending = false;   // allow a retry of a rejected flatten
            }
            if (done)
            {
                if (entryOrder == order) entryOrder = null;
                if (stopOrder == order) stopOrder = null;
                if (targetOrder == order) targetOrder = null;
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            Order o = execution.Order;
            if (o == null) return;
            if ((o.Name == SIG_LONG || o.Name == SIG_SHORT) && (o.OrderState == OrderState.Filled || o.OrderState == OrderState.PartFilled))
            {
                bool isLong = o.Name == SIG_LONG;
                if (!entryCounted)
                {
                    entryCounted = true;
                    dailyTrades++;
                    if (dailyTrades == 1) tradingDaysCount++;
                    bestPriceSinceEntry = o.AverageFillPrice;
                }
                double avg = o.AverageFillPrice;
                initialRiskPoints = Math.Abs(avg - pendingStopPrice);

                // Gap/slippage through the planned stop: get out immediately.
                if ((isLong && avg <= pendingStopPrice) || (!isLong && avg >= pendingStopPrice))
                { FlattenAll("Filled beyond planned stop"); return; }

                double target = Instrument.MasterInstrument.RoundToTickSize(isLong ? avg + pendingRR * initialRiskPoints : avg - pendingRR * initialRiskPoints);
                currentStopPrice = pendingStopPrice;
                int qty = o.Filled;
                if (stopOrder == null)
                {
                    stopOrder = isLong ? ExitLongStopMarket(0, true, qty, currentStopPrice, SIG_STOP, SIG_LONG)
                                       : ExitShortStopMarket(0, true, qty, currentStopPrice, SIG_STOP, SIG_SHORT);
                    targetOrder = isLong ? ExitLongLimit(0, true, qty, target, SIG_TARGET, SIG_LONG)
                                         : ExitShortLimit(0, true, qty, target, SIG_TARGET, SIG_SHORT);
                }
                // further partial fills are synced by SyncProtectiveOrders()
                SaveState(false);
            }
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            if (marketPosition != MarketPosition.Flat) return;
            flattenPending = false;

            // Position closed: cancel leftovers and score the trade.
            if (stopOrder != null)   CancelOrder(stopOrder);
            if (targetOrder != null) CancelOrder(targetOrder);
            lastExitBar = CurrentBar;
            initialRiskPoints = 0; currentStopPrice = 0;
            recoveryProtectionNeeded = false;

            int n = SystemPerformance.AllTrades.Count;
            if (n > lastCountedTradeIdx)
            {
                double pnl = 0;
                for (int i = lastCountedTradeIdx; i < n; i++) pnl += SystemPerformance.AllTrades[i].ProfitCurrency;
                lastCountedTradeIdx = n;
                if (pnl >= 0) { dailyWins++; totalWins++; consecutiveLosses = 0; }
                else
                {
                    dailyLosses++; totalLosses++; consecutiveLosses++; lastLossBar = CurrentBar;
                    if (MaxConsecutiveLosses > 0 && consecutiveLosses >= MaxConsecutiveLosses)
                        LockDay(string.Format("{0} consecutive losses", consecutiveLosses));
                }
                Log(string.Format("TRADE CLOSED  P&L {0:C}  streak {1}  day W/L {2}/{3}", pnl, consecutiveLosses, dailyWins, dailyLosses));
            }
            SaveState(true);
        }

        /// <summary>Keep stop/target quantities equal to the live position (partial fills, adoption).</summary>
        private void SyncProtectiveOrders()
        {
            if (IsFlat()) return;
            int q = Position.Quantity;
            if (stopOrder != null && IsWorking(stopOrder) && stopOrder.Quantity != q) ChangeOrder(stopOrder, q, 0, stopOrder.StopPrice);
            if (targetOrder != null && IsWorking(targetOrder) && targetOrder.Quantity != q) ChangeOrder(targetOrder, q, targetOrder.LimitPrice, 0);
            if (recoveryProtectionNeeded && isLiveContext) ProtectRecoveredPosition();
        }

        private static bool IsWorking(Order o)
        {
            return o.OrderState == OrderState.Working || o.OrderState == OrderState.Accepted;
        }

        /// <summary>Break-even, ATR trailing and drawdown-aware stop. Stops only ever move toward profit.</summary>
        private void ManageOpenPosition(bool closedMode)
        {
            if (IsFlat() || stopOrder == null || !IsWorking(stopOrder)) return;
            bool isLong = Position.MarketPosition == MarketPosition.Long;
            double entry = Position.AveragePrice;
            double last = Close[0];
            double favourable = closedMode ? (isLong ? High[0] : Low[0]) : last;
            bestPriceSinceEntry = isLong ? Math.Max(bestPriceSinceEntry, favourable) : Math.Min(bestPriceSinceEntry, favourable);

            double risk = initialRiskPoints > 0 ? initialRiskPoints : atr[0];
            double move = isLong ? bestPriceSinceEntry - entry : entry - bestPriceSinceEntry;
            double cur = stopOrder.StopPrice;
            double ns = cur;

            if (UseBreakeven && move >= BreakevenTriggerR * risk)
                ns = Better(ns, isLong ? entry + BreakevenOffsetTicks * TickSize : entry - BreakevenOffsetTicks * TickSize, isLong);

            if (UseTrailingStop && move >= TrailStartR * risk)
                ns = Better(ns, isLong ? bestPriceSinceEntry - TrailAtrMultiple * atr[0] : bestPriceSinceEntry + TrailAtrMultiple * atr[0], isLong);

            // Drawdown-aware stop: the loss from here to the stop must never take equity through
            // (threshold + emergency buffer). With an intraday trailing DD this caps open-profit give-back.
            if (UseDrawdownAwareStop)
            {
                double dollarsAllowed = cushion - EmergencyFlattenBuffer;
                double perPoint = Position.Quantity * PointValue;
                if (perPoint > 0)
                {
                    if (dollarsAllowed <= 0) { FlattenAll("Drawdown-aware stop: no room left"); return; }
                    double ddStop = isLong ? last - dollarsAllowed / perPoint : last + dollarsAllowed / perPoint;
                    ns = Better(ns, ddStop, isLong);
                }
            }

            ns = Instrument.MasterInstrument.RoundToTickSize(ns);
            if (isLong ? ns <= cur + TickSize * 0.5 : ns >= cur - TickSize * 0.5) return;   // no improvement

            // A stop that would sit at/through the market is invalid at the exchange -> exit at market instead.
            double minGap = MinStopDistanceTicks * TickSize;
            if (isLong ? ns >= last - minGap : ns <= last + minGap) { FlattenAll("Stop level reached intrabar"); return; }

            ChangeOrder(stopOrder, stopOrder.Quantity, 0, ns);
            currentStopPrice = ns;
        }

        private static double Better(double current, double candidate, bool isLong)
        {
            return isLong ? Math.Max(current, candidate) : Math.Min(current, candidate);
        }

        private void EnforceTimeAndNewsExits()
        {
            if (IsFlat()) return;
            int hhmm = ToHhmm(Time[0]);
            // flatten window runs from FlattenTime until the 18:00 (ET) CME session re-open
            bool pastFlatten = FlattenTime > 0 && hhmm >= FlattenTime && (FlattenTime >= 1800 || hhmm < 1800);
            if (pastFlatten) { FlattenAll("Session flatten time"); return; }
            if (FlattenBeforeNews && InNewsBlackout(Time[0])) FlattenAll("News blackout - flatten");
            if (EmergencyStop || manualHalt) FlattenAll("Emergency stop");
        }

        private void FlattenAll(string reason)
        {
            if (entryOrder != null && IsWorking(entryOrder)) CancelOrder(entryOrder);
            if (IsFlat() || flattenPending) return;      // never stack duplicate market exits
            flattenPending = true;
            Log("FLATTEN: " + reason);
            if (Position.MarketPosition == MarketPosition.Long) ExitLong();
            else ExitShort();
        }

        private void FlattenEntireAccount()
        {
            if (Account == null) return;
            var insts = new List<Instrument>();
            lock (Account.Positions)
                foreach (Position p in Account.Positions)
                    if (p.MarketPosition != MarketPosition.Flat) insts.Add(p.Instrument);
            if (insts.Count > 0) { Log("Flattening entire account: " + insts.Count + " instrument(s)"); Account.Flatten(insts); }
        }

        /// <summary>After a restart with "Adopt account position", protect the adopted position immediately.</summary>
        private void ProtectRecoveredPosition()
        {
            recoveryProtectionNeeded = false;
            if (IsFlat() || stopOrder != null) return;
            bool isLong = Position.MarketPosition == MarketPosition.Long;
            int q = Position.Quantity;
            double entry = Position.AveragePrice;
            double atrDist = 1.5 * atr[0];
            double ddDist = Math.Max(TickSize * MinStopDistanceTicks, (cushion - SafetyBuffer) / Math.Max(1e-9, q * PointValue));
            double dist = Math.Min(atrDist, ddDist);
            double stopPx = Instrument.MasterInstrument.RoundToTickSize(isLong ? Close[0] - dist : Close[0] + dist);
            initialRiskPoints = Math.Abs(entry - stopPx);
            bestPriceSinceEntry = Close[0];
            Log(string.Format("RECOVERY: adopted {0} x{1} @ {2}; protective stop {3}", Position.MarketPosition, q, entry, stopPx));
            stopOrder = isLong ? ExitLongStopMarket(0, true, q, stopPx, SIG_RECOVERY_STOP, "")
                               : ExitShortStopMarket(0, true, q, stopPx, SIG_RECOVERY_STOP, "");
        }

        // =============================================================================================
        //  5. SAFETY: sessions, news, connection, manual stop
        // =============================================================================================
        private DateTime ToTradingTz(DateTime t)
        {
            try { return TimeZoneInfo.ConvertTime(t, Core.Globals.GeneralOptions.TimeZoneInfo, tradingTz); }
            catch { return t; }
        }

        private int ToHhmm(DateTime t) { DateTime x = ToTradingTz(t); return x.Hour * 100 + x.Minute; }

        private bool InTradingWindow(DateTime t)
        {
            int h = ToHhmm(t);
            bool w1 = Window1Start > 0 && h >= Window1Start && h < Window1End;
            bool w2 = Window2Start > 0 && h >= Window2Start && h < Window2End;
            return w1 || w2;
        }

        private bool InNewsBlackout(DateTime barTime)
        {
            DateTime t = ToTradingTz(barTime);
            foreach (int hhmm in dailyNewsTimes)
            {
                DateTime ev = t.Date.AddHours(hhmm / 100).AddMinutes(hhmm % 100);
                if (t >= ev.AddMinutes(-NewsMinutesBefore) && t <= ev.AddMinutes(NewsMinutesAfter)) return true;
            }
            foreach (DateTime ev in datedNewsTimes)
                if (t >= ev.AddMinutes(-NewsMinutesBefore) && t <= ev.AddMinutes(NewsMinutesAfter)) return true;
            return false;
        }

        protected override void OnConnectionStatusUpdate(ConnectionStatusEventArgs e)
        {
            bool ok = e.Status == ConnectionStatus.Connected && e.PriceStatus == ConnectionStatus.Connected;
            if (!ok && !connectionLost)
            {
                connectionLost = true;
                Log("CONNECTION LOST - new entries disabled. Broker-side stop/target orders remain at the exchange.");
            }
            else if (ok && connectionLost)
            {
                connectionLost = false;
                reconnectTimeUtc = DateTime.UtcNow;
                Log(string.Format("Connection restored - entries resume after {0}s grace period.", ReconnectGraceSeconds));
            }
        }

        private void CreateChartButtons()
        {
            chartWindow = Window.GetWindow(ChartControl.Parent) as Chart;
            if (chartWindow == null) return;

            btnFlatten = new System.Windows.Controls.Button
            {
                Content = "PG EMERGENCY FLATTEN", Background = Brushes.DarkRed, Foreground = Brushes.White,
                FontWeight = FontWeights.Bold, Margin = new Thickness(6, 0, 2, 0), Padding = new Thickness(6, 0, 6, 0)
            };
            btnFlatten.Click += OnFlattenClick;

            btnPause = new System.Windows.Controls.Button
            {
                Content = "PG PAUSE", Background = Brushes.DarkGoldenrod, Foreground = Brushes.Black,
                Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(6, 0, 6, 0)
            };
            btnPause.Click += OnPauseClick;

            chartWindow.MainMenu.Add(btnFlatten);
            chartWindow.MainMenu.Add(btnPause);
        }

        private void RemoveChartButtons()
        {
            if (chartWindow == null) return;
            if (btnFlatten != null) { btnFlatten.Click -= OnFlattenClick; chartWindow.MainMenu.Remove(btnFlatten); btnFlatten = null; }
            if (btnPause != null)   { btnPause.Click -= OnPauseClick;     chartWindow.MainMenu.Remove(btnPause);   btnPause = null; }
        }

        private void OnFlattenClick(object sender, RoutedEventArgs e)
        {
            if (System.Windows.MessageBox.Show("Flatten this strategy's position and HALT all new entries?", "PropGuardian",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes) return;
            TriggerCustomEvent(o =>
            {
                manualHalt = true;
                FlattenAll("Manual emergency flatten button");
                SaveState(true);
            }, null);
            if (btnPause != null) btnPause.Content = "PG RESUME";
        }

        private void OnPauseClick(object sender, RoutedEventArgs e)
        {
            bool resume = manualHalt;
            if (resume && System.Windows.MessageBox.Show("Resume automated entries?", "PropGuardian", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
            TriggerCustomEvent(o => { manualHalt = !resume; Log(manualHalt ? "Paused by user" : "Resumed by user"); SaveState(true); }, null);
            btnPause.Content = resume ? "PG PAUSE" : "PG RESUME";
        }

        // =============================================================================================
        //  LIVE CONTEXT + PERSISTENCE (restart recovery)
        // =============================================================================================
        private void InitializeLiveContext()
        {
            isLiveContext = true;
            realizedAtRealtimeStart = StrategyCumProfit();
            lastCountedTradeIdx = SystemPerformance.AllTrades.Count;
            pendingAttemptReset = false;
            // historical virtual stats must not leak into live risk decisions
            dailyTrades = dailyWins = dailyLosses = totalWins = totalLosses = consecutiveLosses = 0;
            accountFailed = targetReached = dailyLocked = thresholdLocked = false;
            dailyLockReason = ""; tradingDaysCount = 0;
            lastEntryBar = lastExitBar = lastLossBar = -1000;
            reconnectTimeUtc = DateTime.MinValue;

            if (ResetPersistedState) DeleteStateFiles();

            liveBaseBalance = StartingBalance;
            evalBase = StartingBalance;
            bool loaded = LoadState();

            closedBalance = GetClosedBalance();
            double unr, b, w;
            GetUnrealized(false, out unr, out b, out w);
            openEquity = closedBalance + unr;

            if (!loaded)
            {
                hwm = Math.Max(StartingBalance, HwmIncludesUnrealized ? openEquity : closedBalance);
                threshold = StartingBalance - MaxDrawdown;
                dayStartEquity = openEquity;
                sessionIterator.GetNextSession(Time[0], true);
                tradingDay = sessionIterator.ActualTradingDayExchange;
            }
            // Manual sync with the firm's dashboard always wins (never trust our own estimate over the firm's).
            if (HighWaterMarkOverride > 0) hwm = HighWaterMarkOverride;
            RecomputeThreshold();
            if (ThresholdOverride > 0) threshold = ThresholdOverride;
            if (!loaded) liveBaseBalance = closedBalance;

            // New trading day since the state was saved?
            sessionIterator.GetNextSession(Time[0], true);
            if (sessionIterator.ActualTradingDayExchange != tradingDay)
            {
                if (TrailMode == PropGuardian.DrawdownTrailMode.EndOfDay && closedBalance > hwm) { hwm = closedBalance; RecomputeThreshold(); }
                tradingDay = sessionIterator.ActualTradingDayExchange;
                dayStartEquity = openEquity;
                dailyTrades = dailyWins = dailyLosses = consecutiveLosses = 0;
                dailyLocked = false; dailyLockReason = "";
            }

            if (!IsFlat()) recoveryProtectionNeeded = true;
            Log(string.Format("LIVE START  account={0}  balance={1:C}  HWM={2:C}  threshold={3:C}  cushion={4:C}  stateLoaded={5}",
                Account != null ? Account.Name : "?", closedBalance, hwm, threshold, openEquity - threshold, loaded));
            if (EmergencyStop) Log("EmergencyStop property is ON - no entries will be placed.");
            SaveState(true);
        }

        private string StateDir { get { return Path.Combine(Core.Globals.UserDataDir, "PropGuardian"); } }
        private static string Safe(string s) { foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s.Replace(' ', '_'); }
        private string AccountFile  { get { return Path.Combine(StateDir, Safe(Account.Name) + "_" + Safe(StateKey) + "_account.state"); } }
        private string InstanceFile { get { return Path.Combine(StateDir, Safe(Account.Name) + "_" + Safe(StateKey) + "_" + Safe(Instrument.FullName) + ".state"); } }

        private void SaveState(bool force)
        {
            if (!isLiveContext || Account == null) return;
            if (!force && (DateTime.UtcNow - lastSaveUtc).TotalSeconds < 5) return;
            lastSaveUtc = DateTime.UtcNow;
            try
            {
                lock (FileLock)
                {
                    Directory.CreateDirectory(StateDir);
                    // Account-level state is shared by every PropGuardian instance on the account: merge conservatively.
                    var acc = ReadKv(AccountFile);
                    string fileDay = Get(acc, "TradingDay", "");
                    string myDay = tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    bool sameDay = fileDay == myDay;
                    hwm = Math.Max(hwm, GetD(acc, "HWM", hwm));
                    threshold = Math.Max(threshold, GetD(acc, "Threshold", threshold));
                    thresholdLocked |= GetB(acc, "ThresholdLocked");
                    accountFailed   |= GetB(acc, "AccountFailed");
                    targetReached   |= GetB(acc, "TargetReached");
                    if (sameDay && GetB(acc, "DailyLocked") && !dailyLocked) { dailyLocked = true; dailyLockReason = Get(acc, "DailyLockReason", "locked by other instance"); }
                    tradingDaysCount = Math.Max(tradingDaysCount, (int)GetD(acc, "TradingDays", 0));

                    acc["StartingBalance"] = D(evalBase);
                    acc["HWM"] = D(hwm);
                    acc["Threshold"] = D(threshold);
                    acc["ThresholdLocked"] = thresholdLocked.ToString();
                    acc["AccountFailed"] = accountFailed.ToString();
                    acc["TargetReached"] = targetReached.ToString();
                    acc["TradingDay"] = myDay;
                    acc["DayStartEquity"] = D(sameDay ? GetD(acc, "DayStartEquity", dayStartEquity) : dayStartEquity);
                    acc["DailyLocked"] = dailyLocked.ToString();
                    acc["DailyLockReason"] = dailyLockReason;
                    acc["TradingDays"] = tradingDaysCount.ToString(CultureInfo.InvariantCulture);
                    acc["LastClosedBalance"] = D(closedBalance);
                    acc["SavedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                    WriteKv(AccountFile, acc);

                    var inst = new Dictionary<string, string>
                    {
                        { "TradingDay", myDay },
                        { "DailyTrades", dailyTrades.ToString(CultureInfo.InvariantCulture) },
                        { "DailyWins", dailyWins.ToString(CultureInfo.InvariantCulture) },
                        { "DailyLosses", dailyLosses.ToString(CultureInfo.InvariantCulture) },
                        { "TotalWins", totalWins.ToString(CultureInfo.InvariantCulture) },
                        { "TotalLosses", totalLosses.ToString(CultureInfo.InvariantCulture) },
                        { "ConsecutiveLosses", consecutiveLosses.ToString(CultureInfo.InvariantCulture) },
                        { "ManualHalt", manualHalt.ToString() },
                    };
                    WriteKv(InstanceFile, inst);
                }
            }
            catch (Exception ex) { Log("State save failed: " + ex.Message); }
        }

        private bool LoadState()
        {
            if (Account == null) return false;
            try
            {
                lock (FileLock)
                {
                    var acc = ReadKv(AccountFile);
                    if (acc.Count == 0) return false;
                    evalBase = GetD(acc, "StartingBalance", StartingBalance);
                    hwm = GetD(acc, "HWM", StartingBalance);
                    threshold = GetD(acc, "Threshold", StartingBalance - MaxDrawdown);
                    thresholdLocked = GetB(acc, "ThresholdLocked");
                    accountFailed = GetB(acc, "AccountFailed");
                    targetReached = GetB(acc, "TargetReached");
                    DateTime d;
                    tradingDay = DateTime.TryParseExact(Get(acc, "TradingDay", ""), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
                    dayStartEquity = GetD(acc, "DayStartEquity", StartingBalance);
                    dailyLocked = GetB(acc, "DailyLocked");
                    dailyLockReason = Get(acc, "DailyLockReason", "");
                    tradingDaysCount = (int)GetD(acc, "TradingDays", 0);
                    liveBaseBalance = GetD(acc, "LastClosedBalance", StartingBalance);

                    var inst = ReadKv(InstanceFile);
                    if (Get(inst, "TradingDay", "") == Get(acc, "TradingDay", "?"))
                    {
                        dailyTrades = (int)GetD(inst, "DailyTrades", 0);
                        dailyWins = (int)GetD(inst, "DailyWins", 0);
                        dailyLosses = (int)GetD(inst, "DailyLosses", 0);
                        consecutiveLosses = (int)GetD(inst, "ConsecutiveLosses", 0);
                    }
                    totalWins = (int)GetD(inst, "TotalWins", 0);
                    totalLosses = (int)GetD(inst, "TotalLosses", 0);
                    manualHalt = GetB(inst, "ManualHalt");
                    return true;
                }
            }
            catch (Exception ex) { Log("State load failed (starting fresh): " + ex.Message); return false; }
        }

        private void DeleteStateFiles()
        {
            try { lock (FileLock) { if (File.Exists(AccountFile)) File.Delete(AccountFile); if (File.Exists(InstanceFile)) File.Delete(InstanceFile); } Log("Persisted state reset."); }
            catch (Exception ex) { Log("State reset failed: " + ex.Message); }
        }

        private static Dictionary<string, string> ReadKv(string path)
        {
            var d = new Dictionary<string, string>();
            if (!File.Exists(path)) return d;
            foreach (string line in File.ReadAllLines(path))
            {
                int i = line.IndexOf('=');
                if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1);
            }
            return d;
        }

        private static void WriteKv(string path, Dictionary<string, string> d)
        {
            string tmp = path + ".tmp";
            File.WriteAllLines(tmp, d.Select(kv => kv.Key + "=" + kv.Value));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static string Get(Dictionary<string, string> d, string k, string def) { string v; return d.TryGetValue(k, out v) ? v : def; }
        private static double GetD(Dictionary<string, string> d, string k, double def) { double x; return double.TryParse(Get(d, k, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out x) ? x : def; }
        private static bool GetB(Dictionary<string, string> d, string k) { bool b; return bool.TryParse(Get(d, k, "False"), out b) && b; }
        private static string D(double v) { return v.ToString("R", CultureInfo.InvariantCulture); }

        // =============================================================================================
        //  BACKTEST: evaluation-attempt simulation (pass / fail statistics inside Strategy Analyzer)
        // =============================================================================================
        private void RecordAttemptEnd(bool passed)
        {
            if (isLiveContext || !SimulateEvaluationResets) return;
            if (passed)
            {
                passes++;
                int days = attemptStartDay == DateTime.MinValue ? 0 : Math.Max(1, (int)(tradingDay - attemptStartDay).TotalDays + 1);
                daysToPass.Add(Math.Max(tradingDaysCount, 1));
                Log(string.Format("[Attempt {0}] PASSED  trading days {1}  calendar days {2}", attempts, tradingDaysCount, days));
            }
            else
            {
                fails++;
                Log(string.Format("[Attempt {0}] FAILED  trading days {1}", attempts, tradingDaysCount));
            }
            pendingAttemptReset = true;
        }

        private void StartNewAttempt()
        {
            pendingAttemptReset = false;
            attempts++;
            evalBase = closedBalance;
            hwm = closedBalance;
            threshold = closedBalance - MaxDrawdown;
            thresholdLocked = accountFailed = targetReached = false;
            tradingDaysCount = 0;
            attemptStartDay = tradingDay;
            consecutiveLosses = 0;
        }

        private void PrintAttemptSummary(string label)
        {
            if (!SimulateEvaluationResets || isLiveContext || Bars == null || CurrentBar < BarsRequiredToTrade) return;
            int finished = passes + fails;
            Print(string.Format("===== PropGuardianEA {0} EVALUATION SIMULATION ({1}) =====", label, Instrument != null ? Instrument.FullName : ""));
            Print(string.Format("Attempts finished: {0}   Passed: {1}   Failed: {2}   Pass rate: {3:P1}",
                finished, passes, fails, finished > 0 ? (double)passes / finished : 0));
            if (daysToPass.Count > 0)
                Print(string.Format("Trading days to pass: avg {0:F1}  min {1}  max {2}", daysToPass.Average(), daysToPass.Min(), daysToPass.Max()));
            Print(string.Format("Last attempt still open: {0}", !pendingAttemptReset));
        }

        // =============================================================================================
        //  6. DASHBOARD
        // =============================================================================================
        private void BuildDashboard(bool closedMode)
        {
            if (!ShowDashboard || ChartControl == null) return;
            if (State == State.Historical && CurrentBar < Count - 2) return;           // only build at the end of history
            if (State == State.Realtime && (DateTime.UtcNow - lastDashUtc).TotalMilliseconds < 250) return;
            lastDashUtc = DateTime.UtcNow;

            var rows = new List<DashRow>();
            Action<string, string, DashColor> add = (l, v, c) => rows.Add(new DashRow { Label = l, Value = v, Color = c });

            string status; DashColor sc;
            string why;
            bool canTrade = CanOpenNewTrade(out why);
            if (accountFailed) { status = "FAILED - threshold breached"; sc = DashColor.Red; }
            else if (targetReached && Phase == PropGuardian.AccountPhase.Evaluation) { status = "TARGET REACHED - locked"; sc = DashColor.Green; }
            else if (EmergencyStop || manualHalt) { status = "HALTED (manual)"; sc = DashColor.Red; }
            else if (dailyLocked) { status = "DAY LOCKED: " + dailyLockReason; sc = DashColor.Red; }
            else if (cushion < MaxDrawdown * ReduceRiskBelowCushionPct / 100.0) { status = canTrade ? "CAUTION - reduced risk" : "WAIT: " + why; sc = DashColor.Yellow; }
            else if (canTrade) { status = "ACTIVE - scanning"; sc = DashColor.Green; }
            else { status = "WAIT: " + why; sc = IsFlat() ? DashColor.Yellow : DashColor.Green; }

            double totalProfit = closedBalance - evalBase;
            double progress = ProfitTarget > 0 ? Math.Max(0, Math.Min(1, totalProfit / ProfitTarget)) : 0;
            double curDD = hwm - (BreachOnOpenEquity ? openEquity : closedBalance);
            double cushionPct = MaxDrawdown > 0 ? cushion / MaxDrawdown : 0;
            DashColor cushionColor = cushionPct > 0.6 ? DashColor.Green : cushionPct > 0.3 ? DashColor.Yellow : DashColor.Red;
            string capNote;
            int cap = MaxContractsAllowed(out capNote);
            double usedMiniEq = 0; bool oo, so;
            if (isLiveContext) AccountExposure(out usedMiniEq, out oo, out so);

            add("PropGuardianEA", (isLiveContext ? "LIVE " : "BACKTEST ") + Instrument.FullName + "  " + Phase, DashColor.Header);
            add("Status", status, sc);
            add("Account Balance", closedBalance.ToString("C"), DashColor.Neutral);
            add("Account Equity", openEquity.ToString("C"), openEquity >= closedBalance ? DashColor.Green : DashColor.Yellow);
            add("Daily P&L", dailyPnL.ToString("C"), dailyPnL >= 0 ? DashColor.Green : (DailyLossLimit > 0 && -dailyPnL > DailyLossLimit * 0.6 ? DashColor.Red : DashColor.Yellow));
            add("Total Profit", totalProfit.ToString("C"), totalProfit >= 0 ? DashColor.Green : DashColor.Red);
            add("Target Progress", string.Format("{0} {1:P0}", Bar(progress), progress), progress >= 1 ? DashColor.Green : DashColor.Neutral);
            add("Remaining Target", Math.Max(0, ProfitTarget - totalProfit).ToString("C"), DashColor.Neutral);
            add("High-Water Mark", hwm.ToString("C"), DashColor.Neutral);
            add("DD Threshold", threshold.ToString("C") + (thresholdLocked ? " (locked)" : " (trailing)"), DashColor.Neutral);
            add("Current Drawdown", curDD.ToString("C"), curDD < MaxDrawdown * 0.4 ? DashColor.Green : curDD < MaxDrawdown * 0.7 ? DashColor.Yellow : DashColor.Red);
            add("Remaining Drawdown", string.Format("{0:C} ({1:P0})", cushion, cushionPct), cushionColor);
            add("Current Contracts", string.Format("{0} {1}  (cap {2}, {3})", Position.Quantity, IsMicro() ? "micro" : "mini", cap, capNote), DashColor.Neutral);
            add("Open Positions", isLiveContext ? string.Format("{0}  acct {1:0.#}/{2} mini-eq", Position.MarketPosition, usedMiniEq, MaxMiniContracts) : Position.MarketPosition.ToString(), IsFlat() ? DashColor.Neutral : DashColor.Yellow);
            add("Daily Trades", string.Format("{0} / {1}", dailyTrades, MaxTradesPerDay), dailyTrades >= MaxTradesPerDay ? DashColor.Yellow : DashColor.Neutral);
            add("Winning Trades", string.Format("{0} today / {1} total", dailyWins, totalWins), DashColor.Green);
            add("Losing Trades", string.Format("{0} today / {1} total  (streak {2}/{3})", dailyLosses, totalLosses, consecutiveLosses, MaxConsecutiveLosses), consecutiveLosses > 0 ? DashColor.Yellow : DashColor.Neutral);
            add("Trading Days", string.Format("{0} (min {1})", tradingDaysCount, MinTradingDays), tradingDaysCount >= MinTradingDays ? DashColor.Green : DashColor.Yellow);
            add("Connection", isLiveContext ? (connectionLost ? "LOST" : "OK") : "n/a", connectionLost ? DashColor.Red : DashColor.Green);
            add("Last Signal", lastSignalText, DashColor.Neutral);
            add("Last Block", blockReason, DashColor.Neutral);
            if (!isLiveContext && SimulateEvaluationResets)
                add("Sim Attempts", string.Format("pass {0} / fail {1}", passes, fails), DashColor.Neutral);

            dashRows = rows;
            if (State == State.Realtime) ForceRefresh();
        }

        private static string Bar(double p) { int n = (int)Math.Round(p * 10); return "[" + new string('#', n) + new string('.', 10 - n) + "]"; }

        public override void OnRenderTargetChanged()
        {
            DisposeDxResources();
            if (RenderTarget == null) return;
            dxBg     = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.07f, 0.08f, 0.10f, 0.88f));
            dxBorder = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.35f, 0.38f, 0.45f, 1f));
            dxGreen  = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.20f, 0.85f, 0.35f, 1f));
            dxYellow = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(1.00f, 0.80f, 0.15f, 1f));
            dxRed    = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(1.00f, 0.30f, 0.30f, 1f));
            dxText   = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.90f, 0.92f, 0.95f, 1f));
            dxHeader = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.45f, 0.70f, 1.00f, 1f));
        }

        private void DisposeDxResources()
        {
            foreach (var b in new[] { dxBg, dxBorder, dxGreen, dxYellow, dxRed, dxText, dxHeader }) if (b != null) b.Dispose();
            dxBg = dxBorder = dxGreen = dxYellow = dxRed = dxText = dxHeader = null;
        }

        protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
        {
            base.OnRender(chartControl, chartScale);
            var rows = dashRows;
            if (!ShowDashboard || RenderTarget == null || rows == null || rows.Count == 0 || dxBg == null) return;

            using (var fmt = new SharpDX.DirectWrite.TextFormat(Core.Globals.DirectWriteFactory, "Consolas", (float)DashboardFontSize))
            {
                float lineH = (float)DashboardFontSize * 1.45f;
                float labelW = (float)DashboardFontSize * 10.5f;
                float valueW = (float)DashboardFontSize * 30f;
                float pad = 8f;
                float w = labelW + valueW + 2 * pad + 14f;
                float h = rows.Count * lineH + 2 * pad;
                float x = ChartPanel.X + 8f, y = ChartPanel.Y + 8f;

                var rect = new SharpDX.RectangleF(x, y, w, h);
                RenderTarget.FillRectangle(rect, dxBg);
                RenderTarget.DrawRectangle(rect, dxBorder, 1f);

                float cy = y + pad;
                foreach (var r in rows)
                {
                    SharpDX.Direct2D1.Brush vb = r.Color == DashColor.Green ? dxGreen : r.Color == DashColor.Yellow ? dxYellow
                                               : r.Color == DashColor.Red ? dxRed : r.Color == DashColor.Header ? dxHeader : dxText;
                    if (r.Color == DashColor.Green || r.Color == DashColor.Yellow || r.Color == DashColor.Red)
                        RenderTarget.FillEllipse(new SharpDX.Direct2D1.Ellipse(new SharpDX.Vector2(x + pad + 4f, cy + lineH / 2f - 1f), 4f, 4f), vb);
                    RenderTarget.DrawText(r.Label, fmt, new SharpDX.RectangleF(x + pad + 14f, cy, labelW, lineH), r.Color == DashColor.Header ? dxHeader : dxText);
                    RenderTarget.DrawText(r.Value, fmt, new SharpDX.RectangleF(x + pad + 14f + labelW, cy, valueW, lineH), vb);
                    cy += lineH;
                }
            }
        }

        // =============================================================================================
        //  HELPERS
        // =============================================================================================
        private void ClampInputs()
        {
            // The firm's contract limit can never be raised from the UI.
            if (MaxMiniContracts > FIRM_MAX_MINI) MaxMiniContracts = FIRM_MAX_MINI;
            if (MaxMicroContracts > FIRM_MAX_MICRO) MaxMicroContracts = FIRM_MAX_MICRO;
            if (EmergencyFlattenBuffer >= SafetyBuffer) EmergencyFlattenBuffer = Math.Max(0, SafetyBuffer * 0.5);
            if (Window1End <= Window1Start) Window1Start = 0;
            if (Window2End <= Window2Start) Window2Start = 0;
        }

        private void ParseConfig()
        {
            scalingTiers = new List<KeyValuePair<double, double>>();
            foreach (string part in (ScalingTiers ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = part.Split(':');
                double p, c;
                if (kv.Length == 2 && double.TryParse(kv[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out p)
                    && double.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out c))
                    scalingTiers.Add(new KeyValuePair<double, double>(p, Math.Min(c, FIRM_MAX_MINI)));
            }
            scalingTiers = scalingTiers.OrderBy(k => k.Key).ToList();

            dailyNewsTimes = new List<int>();
            foreach (string s in (NewsTimesDaily ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            { int h; if (int.TryParse(s.Trim().Replace(":", ""), out h)) dailyNewsTimes.Add(h); }

            datedNewsTimes = new List<DateTime>();
            foreach (string s in (NewsDateTimes ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                DateTime d;
                if (DateTime.TryParseExact(s.Trim(), new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                    datedNewsTimes.Add(d);
            }
        }

        private void Log(string msg)
        {
            if (!VerboseLogging && State == State.Historical) return;
            string stamp;
            try { stamp = (State == State.Historical || State == State.Realtime) && CurrentBar >= 0 ? Time[0].ToString("yyyy-MM-dd HH:mm:ss") : DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); }
            catch { stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); }
            Print(string.Format("[PG {0} {1}] {2}", stamp, Instrument != null ? Instrument.MasterInstrument.Name : "", msg));
        }

        // =============================================================================================
        //  PROPERTIES
        // =============================================================================================
        #region 01 Account Rules
        [NinjaScriptProperty, Range(1, double.MaxValue)]
        [Display(Name = "Starting balance ($)", Order = 1, GroupName = "01 Account Rules", Description = "Account size at the start of the evaluation (e.g. 25000/50000). Threshold and target are measured from this.")]
        public double StartingBalance { get; set; }

        [NinjaScriptProperty, Range(1, double.MaxValue)]
        [Display(Name = "Profit target ($)", Order = 2, GroupName = "01 Account Rules")]
        public double ProfitTarget { get; set; }

        [NinjaScriptProperty, Range(1, double.MaxValue)]
        [Display(Name = "Max drawdown ($)", Order = 3, GroupName = "01 Account Rules")]
        public double MaxDrawdown { get; set; }

        [NinjaScriptProperty, Range(1, FIRM_MAX_MINI)]
        [Display(Name = "Max Mini contracts (hard cap 4)", Order = 4, GroupName = "01 Account Rules")]
        public int MaxMiniContracts { get; set; }

        [NinjaScriptProperty, Range(1, FIRM_MAX_MICRO)]
        [Display(Name = "Max Micro contracts (hard cap 40)", Order = 5, GroupName = "01 Account Rules")]
        public int MaxMicroContracts { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Minimum trading days", Order = 6, GroupName = "01 Account Rules")]
        public int MinTradingDays { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Account phase", Order = 7, GroupName = "01 Account Rules", Description = "Evaluation: profit-target lock active. PerformanceAccount: no target lock, PA scaling rules.")]
        public PropGuardian.AccountPhase Phase { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Contract class", Order = 8, GroupName = "01 Account Rules", Description = "Auto detects micros by root symbol (MES, MNQ, MGC, MCL...).")]
        public PropGuardian.ContractClass ContractType { get; set; }
        #endregion

        #region 02 Drawdown Methodology
        [NinjaScriptProperty]
        [Display(Name = "Trailing mode", Order = 1, GroupName = "02 Drawdown Methodology")]
        public PropGuardian.DrawdownTrailMode TrailMode { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "HWM includes unrealized P&L", Order = 2, GroupName = "02 Drawdown Methodology", Description = "Apex-style: open-trade peaks raise the high-water mark.")]
        public bool HwmIncludesUnrealized { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breach checked on open equity", Order = 3, GroupName = "02 Drawdown Methodology", Description = "True: live equity incl. open trades must stay above threshold. False: closed balance only.")]
        public bool BreachOnOpenEquity { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trail lock mode", Order = 4, GroupName = "02 Drawdown Methodology")]
        public PropGuardian.TrailLockMode LockMode { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Trail lock offset ($)", Order = 5, GroupName = "02 Drawdown Methodology", Description = "Threshold stops trailing at StartingBalance + this (Apex: 100; 0 = lock at starting balance).")]
        public double TrailLockOffset { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "HWM override ($, 0=auto)", Order = 6, GroupName = "02 Drawdown Methodology", Description = "Enter the firm dashboard's high-water mark to sync on start.")]
        public double HighWaterMarkOverride { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Threshold override ($, 0=auto)", Order = 7, GroupName = "02 Drawdown Methodology", Description = "Enter the firm dashboard's liquidation threshold to sync on start. Always wins over the EA's own estimate.")]
        public double ThresholdOverride { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use broker account values (live)", Order = 8, GroupName = "02 Drawdown Methodology", Description = "Live: balance/unrealized from the connected account (covers all instruments and manual trades).")]
        public bool UseAccountValuesInRealtime { get; set; }
        #endregion

        #region 03 Risk Management
        [NinjaScriptProperty, Range(1, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 1, GroupName = "03 Risk Management")]
        public double RiskPerTradeDollars { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Risk cap % of remaining DD", Order = 2, GroupName = "03 Risk Management", Description = "Risk per trade is the lower of the $ value and this % of the cushion (0 = off).")]
        public double RiskPctOfCushion { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Safety buffer ($)", Order = 3, GroupName = "03 Risk Management", Description = "No new trade unless cushion minus the trade's full risk stays above this.")]
        public double SafetyBuffer { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Emergency flatten buffer ($)", Order = 4, GroupName = "03 Risk Management", Description = "Open positions are flattened if the cushion falls to this.")]
        public double EmergencyFlattenBuffer { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Daily loss limit ($, 0=off)", Order = 5, GroupName = "03 Risk Management")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Daily profit cap ($, 0=off)", Order = 6, GroupName = "03 Risk Management")]
        public double DailyProfitCap { get; set; }

        [NinjaScriptProperty, Range(0, 50)]
        [Display(Name = "Max consecutive losses", Order = 7, GroupName = "03 Risk Management")]
        public int MaxConsecutiveLosses { get; set; }

        [NinjaScriptProperty, Range(1, 50)]
        [Display(Name = "Max trades per day", Order = 8, GroupName = "03 Risk Management")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty, Range(0, 500)]
        [Display(Name = "Min bars between trades", Order = 9, GroupName = "03 Risk Management")]
        public int MinBarsBetweenTrades { get; set; }

        [NinjaScriptProperty, Range(0, 500)]
        [Display(Name = "Cool-down bars after loss", Order = 10, GroupName = "03 Risk Management")]
        public int CooldownBarsAfterLoss { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Commission per contract RT ($)", Order = 11, GroupName = "03 Risk Management")]
        public double CommissionPerContractRT { get; set; }

        [NinjaScriptProperty, Range(0, 20)]
        [Display(Name = "Slippage ticks (sizing)", Order = 12, GroupName = "03 Risk Management")]
        public int SlippageTicksForSizing { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Target buffer ($)", Order = 13, GroupName = "03 Risk Management", Description = "Lock only once profit >= target + this (covers fees/rounding).")]
        public double TargetBuffer { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close trade when target hit in open equity", Order = 14, GroupName = "03 Risk Management")]
        public bool CloseTradeAtTarget { get; set; }
        #endregion

        #region 04 Trade Management
        [NinjaScriptProperty, Range(0.5, 10)]
        [Display(Name = "Reward:risk ratio", Order = 1, GroupName = "04 Trade Management")]
        public double RewardRiskRatio { get; set; }

        [NinjaScriptProperty, Range(0, 50)]
        [Display(Name = "Stop buffer ticks", Order = 2, GroupName = "04 Trade Management")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty, Range(0.1, 10)]
        [Display(Name = "Min stop (x ATR)", Order = 3, GroupName = "04 Trade Management")]
        public double MinStopAtr { get; set; }

        [NinjaScriptProperty, Range(0.2, 20)]
        [Display(Name = "Max stop (x ATR)", Order = 4, GroupName = "04 Trade Management", Description = "Setups needing a wider stop are skipped (high-risk entry).")]
        public double MaxStopAtr { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use break-even", Order = 5, GroupName = "04 Trade Management")]
        public bool UseBreakeven { get; set; }

        [NinjaScriptProperty, Range(0.1, 10)]
        [Display(Name = "Break-even trigger (R)", Order = 6, GroupName = "04 Trade Management")]
        public double BreakevenTriggerR { get; set; }

        [NinjaScriptProperty, Range(0, 50)]
        [Display(Name = "Break-even offset ticks", Order = 7, GroupName = "04 Trade Management")]
        public int BreakevenOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use ATR trailing stop", Order = 8, GroupName = "04 Trade Management")]
        public bool UseTrailingStop { get; set; }

        [NinjaScriptProperty, Range(0.1, 10)]
        [Display(Name = "Trail start (R)", Order = 9, GroupName = "04 Trade Management")]
        public double TrailStartR { get; set; }

        [NinjaScriptProperty, Range(0.1, 10)]
        [Display(Name = "Trail distance (x ATR)", Order = 10, GroupName = "04 Trade Management")]
        public double TrailAtrMultiple { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Drawdown-aware stop", Order = 11, GroupName = "04 Trade Management", Description = "Tightens the stop so a stop-out can never cross threshold + emergency buffer.")]
        public bool UseDrawdownAwareStop { get; set; }

        [NinjaScriptProperty, Range(1, 50)]
        [Display(Name = "Min stop distance ticks", Order = 12, GroupName = "04 Trade Management")]
        public int MinStopDistanceTicks { get; set; }
        #endregion

        #region 05 Strategy
        [NinjaScriptProperty, Range(2, 500)]
        [Display(Name = "EMA fast", Order = 1, GroupName = "05 Strategy")]
        public int EmaFastPeriod { get; set; }

        [NinjaScriptProperty, Range(2, 1000)]
        [Display(Name = "EMA slow", Order = 2, GroupName = "05 Strategy")]
        public int EmaSlowPeriod { get; set; }

        [NinjaScriptProperty, Range(2, 100)]
        [Display(Name = "RSI period", Order = 3, GroupName = "05 Strategy")]
        public int RsiPeriod { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "RSI long min", Order = 4, GroupName = "05 Strategy")]
        public double RsiLongMin { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "RSI long max", Order = 5, GroupName = "05 Strategy")]
        public double RsiLongMax { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "RSI short min", Order = 6, GroupName = "05 Strategy")]
        public double RsiShortMin { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "RSI short max", Order = 7, GroupName = "05 Strategy")]
        public double RsiShortMax { get; set; }

        [NinjaScriptProperty, Range(2, 100)]
        [Display(Name = "ATR period", Order = 8, GroupName = "05 Strategy")]
        public int AtrPeriod { get; set; }

        [NinjaScriptProperty, Range(2, 100)]
        [Display(Name = "ADX period", Order = 9, GroupName = "05 Strategy")]
        public int AdxPeriod { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Min ADX (chop filter)", Order = 10, GroupName = "05 Strategy")]
        public double MinAdx { get; set; }

        [NinjaScriptProperty, Range(5, 500)]
        [Display(Name = "Chop lookback bars", Order = 11, GroupName = "05 Strategy")]
        public int ChopLookback { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Max EMA-fast crosses in lookback", Order = 12, GroupName = "05 Strategy")]
        public int MaxEmaCrosses { get; set; }

        [NinjaScriptProperty, Range(0, 1000)]
        [Display(Name = "Min ATR (ticks)", Order = 13, GroupName = "05 Strategy", Description = "Dead-market filter.")]
        public int MinAtrTicks { get; set; }

        [NinjaScriptProperty, Range(2, 500)]
        [Display(Name = "Volume SMA period", Order = 14, GroupName = "05 Strategy")]
        public int VolumePeriod { get; set; }

        [NinjaScriptProperty, Range(0, 10)]
        [Display(Name = "Min relative volume", Order = 15, GroupName = "05 Strategy", Description = "SMA(vol,N) / SMA(vol,5N) must be at least this (low-volume filter).")]
        public double MinRelativeVolume { get; set; }

        [NinjaScriptProperty, Range(0, 10)]
        [Display(Name = "Breakout volume multiple", Order = 16, GroupName = "05 Strategy")]
        public double BreakoutVolumeMult { get; set; }

        [NinjaScriptProperty, Range(1, 20)]
        [Display(Name = "Swing strength", Order = 17, GroupName = "05 Strategy")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty, Range(10, 2000)]
        [Display(Name = "S/R level lookback bars", Order = 18, GroupName = "05 Strategy")]
        public int LevelLookbackBars { get; set; }

        [NinjaScriptProperty, Range(1, 100)]
        [Display(Name = "Breakout lookback bars", Order = 19, GroupName = "05 Strategy")]
        public int BreakoutLookbackBars { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Retest tolerance ticks", Order = 20, GroupName = "05 Strategy")]
        public int RetestToleranceTicks { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Breakout buffer ticks", Order = 21, GroupName = "05 Strategy")]
        public int BreakBufferTicks { get; set; }

        [NinjaScriptProperty, Range(1, 100)]
        [Display(Name = "Sweep min penetration ticks", Order = 22, GroupName = "05 Strategy")]
        public int SweepMinTicks { get; set; }

        [NinjaScriptProperty, Range(0, 10)]
        [Display(Name = "Min room to next level (R)", Order = 23, GroupName = "05 Strategy")]
        public double MinRoomR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable breakout & retest", Order = 24, GroupName = "05 Strategy")]
        public bool EnableBreakoutRetest { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable liquidity sweep", Order = 25, GroupName = "05 Strategy")]
        public bool EnableLiquiditySweep { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require VWAP alignment", Order = 26, GroupName = "05 Strategy")]
        public bool RequireVwapAlignment { get; set; }
        #endregion

        #region 06 Sessions & News
        [NinjaScriptProperty]
        [Display(Name = "Trading time zone id", Order = 1, GroupName = "06 Sessions & News", Description = "Windows time-zone id the HHmm values below are expressed in.")]
        public string TradingTimeZoneId { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Window 1 start (HHmm)", Order = 2, GroupName = "06 Sessions & News")]
        public int Window1Start { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Window 1 end (HHmm)", Order = 3, GroupName = "06 Sessions & News")]
        public int Window1End { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Window 2 start (HHmm, 0=off)", Order = 4, GroupName = "06 Sessions & News")]
        public int Window2Start { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Window 2 end (HHmm)", Order = 5, GroupName = "06 Sessions & News")]
        public int Window2End { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Flatten time (HHmm, 0=off)", Order = 6, GroupName = "06 Sessions & News")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Daily news times (HHmm list)", Order = 7, GroupName = "06 Sessions & News", Description = "Blackout every day around these times, e.g. 0830,1000.")]
        public string NewsTimesDaily { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Dated news events", Order = 8, GroupName = "06 Sessions & News", Description = "Comma-separated 'yyyy-MM-dd HH:mm' (e.g. FOMC 2026-12-09 14:00).")]
        public string NewsDateTimes { get; set; }

        [NinjaScriptProperty, Range(0, 240)]
        [Display(Name = "News minutes before", Order = 9, GroupName = "06 Sessions & News")]
        public int NewsMinutesBefore { get; set; }

        [NinjaScriptProperty, Range(0, 240)]
        [Display(Name = "News minutes after", Order = 10, GroupName = "06 Sessions & News")]
        public int NewsMinutesAfter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flatten before news", Order = 11, GroupName = "06 Sessions & News")]
        public bool FlattenBeforeNews { get; set; }
        #endregion

        #region 07 Scaling (PA)
        [NinjaScriptProperty]
        [Display(Name = "Enable scaling", Order = 1, GroupName = "07 Scaling (PA)")]
        public bool EnableScaling { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Scaling tiers (profit:mini-eq)", Order = 2, GroupName = "07 Scaling (PA)", Description = "e.g. 0:2,500:3,1000:4 -> 2 minis (20 micros) until +$500 profit, ...")]
        public string ScalingTiers { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Scale-up min cushion %", Order = 3, GroupName = "07 Scaling (PA)")]
        public double ScaleUpMinCushionPct { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Reduce risk below cushion %", Order = 4, GroupName = "07 Scaling (PA)")]
        public double ReduceRiskBelowCushionPct { get; set; }

        [NinjaScriptProperty, Range(0.05, 1)]
        [Display(Name = "Reduced risk factor", Order = 5, GroupName = "07 Scaling (PA)")]
        public double ReducedRiskFactor { get; set; }

        [NinjaScriptProperty, Range(0.05, 1)]
        [Display(Name = "Loss-streak risk factor", Order = 6, GroupName = "07 Scaling (PA)", Description = "Risk multiplied by this per consecutive loss.")]
        public double LossStreakRiskFactor { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "PA: half contracts until threshold locks", Order = 7, GroupName = "07 Scaling (PA)")]
        public bool PaHalfContractsUntilLocked { get; set; }
        #endregion

        #region 08 Safety
        [NinjaScriptProperty]
        [Display(Name = "EMERGENCY STOP (no entries, flatten)", Order = 1, GroupName = "08 Safety")]
        public bool EmergencyStop { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Only one position per account", Order = 2, GroupName = "08 Safety")]
        public bool OnlyOnePositionPerAccount { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flatten whole account on breach", Order = 3, GroupName = "08 Safety")]
        public bool FlattenAccountOnBreach { get; set; }

        [NinjaScriptProperty, Range(0, 3600)]
        [Display(Name = "Reconnect grace (s)", Order = 4, GroupName = "08 Safety")]
        public int ReconnectGraceSeconds { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Reset persisted state on start", Order = 5, GroupName = "08 Safety", Description = "Use ONLY when starting a brand-new evaluation/account.")]
        public bool ResetPersistedState { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "State key", Order = 6, GroupName = "08 Safety", Description = "Change to keep separate state files for different evaluations on the same account name.")]
        public string StateKey { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Backtest: simulate evaluation resets", Order = 7, GroupName = "08 Safety", Description = "After a simulated pass/fail, start a fresh attempt next session and report pass rate.")]
        public bool SimulateEvaluationResets { get; set; }
        #endregion

        #region 09 Display
        [Display(Name = "Show dashboard", Order = 1, GroupName = "09 Display")]
        public bool ShowDashboard { get; set; }

        [Display(Name = "Show chart buttons", Order = 2, GroupName = "09 Display")]
        public bool ShowChartButtons { get; set; }

        [Display(Name = "Show signal markers", Order = 3, GroupName = "09 Display")]
        public bool ShowSignalMarkers { get; set; }

        [Range(8, 24)]
        [Display(Name = "Dashboard font size", Order = 4, GroupName = "09 Display")]
        public int DashboardFontSize { get; set; }

        [Display(Name = "Verbose logging", Order = 5, GroupName = "09 Display")]
        public bool VerboseLogging { get; set; }
        #endregion
    }
}
