// Minimal compile-only stubs of the NinjaTrader 8 / WPF / SharpDX surface used by PropGuardianEA.cs.
// Purpose: let CI / Linux catch typos and type errors with `mcs` (see tools/check_strategy.sh).
// These stubs do NOT emulate behaviour and are NOT used by NinjaTrader itself.
#pragma warning disable 0067, 0649, 0169, 0414
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace System.Windows
{
    public class Thickness { public Thickness(double l, double t, double r, double b) { } }
    public struct FontWeight { }
    public static class FontWeights { public static FontWeight Bold; }
    public class RoutedEventArgs : EventArgs { }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);
    public class DependencyObject { }
    public class Window : DependencyObject { public static Window GetWindow(DependencyObject o) { return null; } }
    public enum MessageBoxButton { OK, YesNo }
    public enum MessageBoxImage { None, Warning, Question }
    public enum MessageBoxResult { None, Yes, No }
    public static class MessageBox { public static MessageBoxResult Show(string a, string b, MessageBoxButton c, MessageBoxImage d) { return MessageBoxResult.Yes; } }
}
namespace System.Windows.Media
{
    public class Brush { }
    public static class Brushes { public static Brush DarkRed, White, DarkGoldenrod, Black, LimeGreen, Red; }
}
namespace System.Windows.Controls
{
    public class Button : System.Windows.DependencyObject
    {
        public object Content; public System.Windows.Media.Brush Background, Foreground;
        public System.Windows.FontWeight FontWeight; public System.Windows.Thickness Margin, Padding;
        public event System.Windows.RoutedEventHandler Click;
    }
}
namespace System.Windows.Threading
{
    public class Dispatcher { public void InvokeAsync(Action a) { } }
}

namespace SharpDX
{
    public struct Color4 { public Color4(float r, float g, float b, float a) { } }
    public struct Vector2 { public Vector2(float x, float y) { } }
    public struct RectangleF { public RectangleF(float x, float y, float w, float h) { } }
    namespace Direct2D1
    {
        public class Brush : IDisposable { public void Dispose() { } }
        public class SolidColorBrush : Brush { public SolidColorBrush(RenderTarget rt, Color4 c) { } }
        public struct Ellipse { public Ellipse(Vector2 c, float rx, float ry) { } }
        public class RenderTarget
        {
            public void FillRectangle(RectangleF r, Brush b) { }
            public void DrawRectangle(RectangleF r, Brush b, float w) { }
            public void FillEllipse(Ellipse e, Brush b) { }
            public void DrawText(string s, DirectWrite.TextFormat f, RectangleF r, Brush b) { }
        }
    }
    namespace DirectWrite
    {
        public class Factory { }
        public class TextFormat : IDisposable { public TextFormat(Factory f, string fam, float size) { } public void Dispose() { } }
    }
}

namespace NinjaTrader.Core
{
    public class GeneralOptionsC { public TimeZoneInfo TimeZoneInfo; }
    public static class Globals
    {
        public static string UserDataDir = "";
        public static GeneralOptionsC GeneralOptions = new GeneralOptionsC();
        public static SharpDX.DirectWrite.Factory DirectWriteFactory;
    }
}

namespace NinjaTrader.Cbi
{
    public enum MarketPosition { Flat, Long, Short }
    public enum OrderState { Accepted, Cancelled, Filled, PartFilled, Rejected, Submitted, Working, Unknown }
    public enum OrderAction { Buy, Sell, SellShort, BuyToCover }
    public enum ErrorCode { NoError }
    public enum AccountItem { CashValue, UnrealizedProfitLoss, RealizedProfitLoss }
    public enum Currency { UsDollar }
    public enum ConnectionStatus { Connected, ConnectionLost, Disconnected }
    public enum PerformanceUnit { Currency, Points, Ticks }
    public class MasterInstrument { public string Name; public double PointValue; public double RoundToTickSize(double p) { return p; } }
    public class Instrument { public string FullName; public MasterInstrument MasterInstrument; }
    public class Order
    {
        public string Name; public OrderState OrderState; public int Quantity, Filled;
        public double StopPrice, LimitPrice, AverageFillPrice; public OrderAction OrderAction;
    }
    public class Execution { public Order Order; public double Price; public DateTime Time; public MarketPosition MarketPosition; public int Quantity; public double Commission; }
    public class Position
    {
        public MarketPosition MarketPosition; public int Quantity; public double AveragePrice; public Instrument Instrument;
        public double GetUnrealizedProfitLoss(PerformanceUnit u, double price) { return 0; }
    }
    public class Account
    {
        public string Name; public List<Position> Positions = new List<Position>();
        public double Get(AccountItem i, Currency c) { return 0; }
        public void Flatten(ICollection<Instrument> i) { }
    }
    public class ConnectionStatusEventArgs : EventArgs { public ConnectionStatus Status, PriceStatus; }
}

namespace NinjaTrader.Data
{
    public enum BarsPeriodType { Minute, Second, Day, Tick }
    public class BarsPeriod { public BarsPeriodType BarsPeriodType; public int Value; }
    public class Bars { public bool IsFirstBarOfSession, IsTickReplay; public int Count; }
    public class SessionIterator
    {
        public SessionIterator(Bars b) { }
        public DateTime ActualTradingDayExchange;
        public bool GetNextSession(DateTime t, bool includesEndTimeStamp) { return true; }
    }
}

namespace NinjaTrader.Gui { public class Dummy { } }
namespace NinjaTrader.Gui.Tools { public class Dummy { } }
namespace NinjaTrader.Gui.Chart
{
    public class ChartPanel { public float X, Y, W, H; }
    public class ChartScale { }
    public class ChartControl : System.Windows.DependencyObject
    {
        public System.Windows.Threading.Dispatcher Dispatcher = new System.Windows.Threading.Dispatcher();
        public System.Windows.DependencyObject Parent;
    }
    public class Chart : System.Windows.Window { public ObservableCollection<object> MainMenu = new ObservableCollection<object>(); }
}

namespace NinjaTrader.NinjaScript
{
    using NinjaTrader.Cbi;
    using NinjaTrader.Data;
    using NinjaTrader.Gui.Chart;

    public enum State { SetDefaults, Configure, DataLoaded, Historical, Transition, Realtime, Terminated }
    public enum Calculate { OnBarClose, OnEachTick, OnPriceChange }
    public enum EntryHandling { AllEntries, UniqueEntries }
    public enum MaximumBarsLookBack { TwoHundredFiftySix, Infinite }
    public enum OrderFillResolution { Standard, High }
    public enum StartBehavior { WaitUntilFlat, ImmediatelySubmit, AdoptAccountPosition }
    public enum TimeInForce { Day, Gtc }
    public enum RealtimeErrorHandling { StopCancelClose, IgnoreAllErrors }
    public enum StopTargetHandling { PerEntryExecution, ByStrategyPosition }
    public enum ConnectionLossHandling { KeepRunning, Recalculate, StopStrategy }

    public class NinjaScriptPropertyAttribute : Attribute { }

    public interface ISeries<T> { T this[int barsAgo] { get; } }
    public class PriceSeries : ISeries<double> { public double this[int i] { get { return 0; } } }
    public class TimeSeries { public DateTime this[int i] { get { return DateTime.MinValue; } } }

    public class Trade { public Execution Entry, Exit; public int Quantity; public double ProfitCurrency; }
    public class TradesPerfCurrency { public double CumProfit; }
    public class TradesPerformance { public TradesPerfCurrency Currency = new TradesPerfCurrency(); }
    public class TradeCollection : List<Trade> { public TradesPerformance TradesPerformance = new TradesPerformance(); }
    public class SystemPerformance { public TradeCollection AllTrades = new TradeCollection(); }

    public abstract class NinjaScriptBase
    {
        public string Name, Description;
        public State State;
        public Calculate Calculate;
        public int CurrentBar, BarsInProgress, BarsRequiredToTrade, Count;
        public bool IsFirstTickOfBar;
        public Bars Bars; public BarsPeriod BarsPeriod;
        public Instrument Instrument; public double TickSize;
        public PriceSeries Open, High, Low, Close, Volume; public TimeSeries Time;
        public ChartControl ChartControl; public ChartPanel ChartPanel;
        public SharpDX.Direct2D1.RenderTarget RenderTarget;
        public void Print(string s) { }
        public void TriggerCustomEvent(Action<object> a, object state) { }
        public void ForceRefresh() { }
        protected virtual void OnStateChange() { }
        protected virtual void OnBarUpdate() { }
    }
}

namespace NinjaTrader.NinjaScript.Indicators
{
    using NinjaTrader.NinjaScript;
    public class Indicator : NinjaScriptBase, ISeries<double> { public double this[int i] { get { return 0; } } }
    public class EMA : Indicator { } public class RSI : Indicator { } public class ATR : Indicator { }
    public class ADX : Indicator { } public class SMA : Indicator { }
}

namespace NinjaTrader.NinjaScript.DrawingTools
{
    public static class Draw
    {
        public static object ArrowUp(NinjaTrader.NinjaScript.NinjaScriptBase o, string tag, bool auto, int barsAgo, double y, System.Windows.Media.Brush b) { return null; }
        public static object ArrowDown(NinjaTrader.NinjaScript.NinjaScriptBase o, string tag, bool auto, int barsAgo, double y, System.Windows.Media.Brush b) { return null; }
    }
}

namespace NinjaTrader.NinjaScript.Strategies
{
    using NinjaTrader.Cbi;
    using NinjaTrader.Data;
    using NinjaTrader.Gui.Chart;
    using NinjaTrader.NinjaScript.Indicators;

    public abstract class Strategy : NinjaScriptBase
    {
        public int EntriesPerDirection, ExitOnSessionCloseSeconds, Slippage;
        public EntryHandling EntryHandling; public bool IsExitOnSessionCloseStrategy, IsFillLimitOnTouch, TraceOrders;
        public bool IsInstantiatedOnEachOptimizationIteration, IsAdoptAccountPositionAware;
        public MaximumBarsLookBack MaximumBarsLookBack; public OrderFillResolution OrderFillResolution;
        public StartBehavior StartBehavior; public TimeInForce TimeInForce;
        public RealtimeErrorHandling RealtimeErrorHandling; public StopTargetHandling StopTargetHandling;
        public ConnectionLossHandling ConnectionLossHandling;
        public Account Account; public Position Position; public SystemPerformance SystemPerformance;

        protected EMA EMA(int p) { return null; } protected RSI RSI(int p, int s) { return null; }
        protected ATR ATR(int p) { return null; } protected ADX ADX(int p) { return null; }
        protected SMA SMA(ISeries<double> s, int p) { return null; }
        protected void AddChartIndicator(Indicator i) { }

        protected Order EnterLong(int q, string s) { return null; }
        protected Order EnterShort(int q, string s) { return null; }
        protected Order ExitLong() { return null; }
        protected Order ExitShort() { return null; }
        protected Order ExitLongStopMarket(int bip, bool live, int q, double stop, string s, string from) { return null; }
        protected Order ExitShortStopMarket(int bip, bool live, int q, double stop, string s, string from) { return null; }
        protected Order ExitLongLimit(int bip, bool live, int q, double limit, string s, string from) { return null; }
        protected Order ExitShortLimit(int bip, bool live, int q, double limit, string s, string from) { return null; }
        protected void ChangeOrder(Order o, int q, double limit, double stop) { }
        protected void CancelOrder(Order o) { }

        protected virtual void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment) { }
        protected virtual void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time) { }
        protected virtual void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition) { }
        protected virtual void OnConnectionStatusUpdate(ConnectionStatusEventArgs e) { }
        public virtual void OnRenderTargetChanged() { }
        protected virtual void OnRender(ChartControl chartControl, ChartScale chartScale) { }
    }
}

// System.ComponentModel.DataAnnotations is not shipped with mono-mcs; stub the two attributes used.
namespace System.ComponentModel.DataAnnotations
{
    public class RangeAttribute : Attribute { public RangeAttribute(int a, int b) { } public RangeAttribute(double a, double b) { } }
    public class DisplayAttribute : Attribute { public string Name, GroupName, Description; public int Order; }
}
