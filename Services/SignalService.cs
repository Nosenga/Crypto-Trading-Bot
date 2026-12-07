using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TradingBot.Data;
using TradingBot.Models;

namespace TradingBot.Services
{
    public class SignalService : ISignalService
    {
        private readonly AppDbContext _context;
        private readonly IMarketDataService _marketDataService;
        private readonly INewsService _newsService;
        private readonly ILogger<SignalService> _logger;
        private readonly IConfiguration _configuration;

        public SignalService(
            AppDbContext context,
            IMarketDataService marketDataService,
            INewsService newsService,
            ILogger<SignalService> logger,
            IConfiguration configuration)
        {
            _context = context;
            _marketDataService = marketDataService;
            _newsService = newsService;
            _logger = logger;
            _configuration = configuration;
        }

        public async Task<List<Signal>> GenerateSignalsAsync(string symbol)
        {
            var allowedSymbols = GetAllowedSymbols();
            if (string.IsNullOrWhiteSpace(symbol))
                return new List<Signal>();

            symbol = symbol.Trim().ToUpperInvariant();
            if (!allowedSymbols.Contains(symbol, StringComparer.Ordinal))
                return new List<Signal>();

            var enforceNewsVeto = _configuration.GetValue<bool>(
                "TradingBot:News:EnforceVeto", false);
            var signals = new List<Signal>();

            var macroCandle = await _context.MarketData
                .Where(m => m.Symbol == symbol &&
                    m.Timeframe == "1h" && m.IsClosed)
                .OrderByDescending(m => m.Timestamp)
                .FirstOrDefaultAsync();

            var hasBullishTrendMacro =
                macroCandle?.SMA50 is decimal macroSma50 &&
                macroCandle.ADX is decimal macroAdx &&
                macroCandle.Close > macroSma50 &&
                macroAdx >= 25m;
            var isRangingRegime =
                macroCandle?.ADX is decimal rangingAdx &&
                rangingAdx < 20m;

            var data = await _context.MarketData
                .Where(m => m.Symbol == symbol &&
                    m.Timeframe == "15m" && m.IsClosed)
                .OrderByDescending(m => m.Timestamp)
                .Take(100)
                .ToListAsync();

            if (data.Count == 0) return signals;

            data.Reverse();
            var latest = data.Last();
            var hasEntryHistory = data.Count >= 50;
            var canEnterTrend = hasEntryHistory && hasBullishTrendMacro;

            if (data.Count >= 2)
            {
                AddSignalIfAllowed(
                    AnalyzeMASignal(data, latest), canEnterTrend);
                AddSignalIfAllowed(
                    AnalyzeMACDSignal(data, latest), canEnterTrend);
            }

            if (data.Count >= 1)
            {
                AddSignalIfAllowed(
                    AnalyzeConfluenceSignal(latest), canEnterTrend);
                AddSignalIfAllowed(
                    AnalyzeBollingerSignal(latest), canEnterTrend);

                AddSignalIfAllowed(
                    AnalyzeRSISignal(latest),
                    hasEntryHistory && isRangingRegime);

                AddSignalIfAllowed(
                    AnalyzeBollingerReversionSignal(latest),
                    hasEntryHistory && isRangingRegime);

                if (data.Count >= 50 && hasBullishTrendMacro)
                {
                    var volumeBreakoutSignal =
                        AnalyzeVolumeBreakoutSignal(data, latest);
                    if (volumeBreakoutSignal != null)
                        signals.Add(volumeBreakoutSignal);
                }

                if (hasEntryHistory && _configuration.GetValue<bool>(
                        "TradingBot:MicroTargetMode:Enabled"))
                {
                    var microTargetSignal = AnalyzeMicroTargetSignal(latest);
                    if (microTargetSignal != null)
                        signals.Add(microTargetSignal);
                }
            }

            foreach (var signal in signals)
                signal.ExpiresAt = CalculateExpiry(signal);

            // Save signals
            if (signals.Any())
            {
                // Phase 8: News Sentiment Veto
                var sentimentScore = await _newsService.GetCurrentMarketSentimentAsync();
                var validSignals = new List<Signal>();

                foreach (var signal in signals)
                {
                    if ((signal.Type == SignalType.Buy ||
                         signal.Type == SignalType.StrongBuy) &&
                        sentimentScore <= -0.3)
                    {
                        if (enforceNewsVeto)
                        {
                            var vetoDuplicate = await _context.Signals.FirstOrDefaultAsync(s =>
                                s.Symbol == signal.Symbol &&
                                s.Source == signal.Source &&
                                s.Type == signal.Type &&
                                s.CandleTimestamp == signal.CandleTimestamp);
                            if (vetoDuplicate is null)
                            {
                                signal.RejectionReason = "News veto blocked the buy.";
                                _context.Signals.Add(signal);
                                await _context.SaveChangesAsync();
                            }
                            else if (SetNewsVetoReasonIfMissing(vetoDuplicate))
                            {
                                await _context.SaveChangesAsync();
                            }
                            _logger.LogWarning(
                                "VETOED Buy signal for {Symbol}. News sentiment is too bearish ({Score}).",
                                symbol, sentimentScore);
                            continue;
                        }

                        _logger.LogInformation(
                            "[Log-Only] Would have vetoed Buy signal for {Symbol} due to news ({Score}).",
                            symbol, sentimentScore);
                    }

                    var exists = await _context.Signals.AnyAsync(s =>
                        s.Symbol == signal.Symbol &&
                        s.Source == signal.Source &&
                        s.Type == signal.Type &&
                        s.CandleTimestamp == signal.CandleTimestamp);

                    if (!exists)
                        validSignals.Add(signal);
                }

                if (validSignals.Any())
                {
                    _context.Signals.AddRange(validSignals);
                    await _context.SaveChangesAsync();
                    _logger.LogInformation(
                        "Generated {Count} signals for {Symbol} (Sentiment: {Score:F2})",
                        validSignals.Count, symbol, sentimentScore);
                }
            }

            return signals;

            void AddSignalIfAllowed(Signal? signal, bool allowBuy)
            {
                if (signal == null)
                    return;

                if (signal.Type is SignalType.Sell or SignalType.StrongSell ||
                    allowBuy)
                {
                    signals.Add(signal);
                }
            }
        }

        private static Signal? AnalyzeMicroTargetSignal(MarketData latest)
        {
            if (latest.RSI is not decimal rsi || rsi >= 45m)
                return null;

            return new Signal
            {
                Symbol = latest.Symbol,
                Type = SignalType.Buy,
                Price = latest.Close,
                Confidence = 65,
                Source = "MicroTarget (15m)",
                Reason = $"Micro-Target shallow RSI dip at {rsi:F1}",
                CandleTimestamp = latest.Timestamp
            };
        }

        private static DateTime CalculateExpiry(Signal signal) =>
            signal.Source.Contains("(15m)", StringComparison.OrdinalIgnoreCase)
                // Expire one 15-minute bar after candle close: candle open + 30 minutes.
                ? signal.CandleTimestamp.AddMinutes(30)
                : signal.GeneratedAt.AddMinutes(60);

        private static bool SetNewsVetoReasonIfMissing(Signal signal)
        {
            if (!string.IsNullOrWhiteSpace(signal.RejectionReason))
                return false;
            signal.RejectionReason = "News veto blocked the buy.";
            return true;
        }

        private Signal? AnalyzeMASignal(List<MarketData> data, MarketData latest)
        {
            if (data.Count < 2) return null;

            var previous = data[^2];

            if (latest.SMA20.HasValue && latest.SMA50.HasValue &&
                previous.SMA20.HasValue && previous.SMA50.HasValue)
            {
                // Golden Cross
                if (previous.SMA20 <= previous.SMA50 &&
                    latest.SMA20 > latest.SMA50)
                {
                    return new Signal
                    {
                        Symbol = latest.Symbol,
                        Type = SignalType.Buy,
                        Price = latest.Close,
                        Confidence = 72,
                        Source = "MA Crossover (15m)",
                        Reason = "Golden Cross: SMA20 crossed above SMA50",
                        CandleTimestamp = latest.Timestamp
                    };
                }

                // Death Cross
                if (previous.SMA20 >= previous.SMA50 &&
                    latest.SMA20 < latest.SMA50)
                {
                    return new Signal
                    {
                        Symbol = latest.Symbol,
                        Type = SignalType.Sell,
                        Price = latest.Close,
                        Confidence = 70,
                        Source = "MA Crossover (15m)",
                        Reason = "Death Cross: SMA20 crossed below SMA50",
                        CandleTimestamp = latest.Timestamp
                    };
                }
            }

            return null;
        }

        private Signal? AnalyzeRSISignal(MarketData latest)
        {
            if (!latest.RSI.HasValue) return null;

            // Convert the decimal RSI to double so we can do math easily
            double currentRSI = (double)latest.RSI.Value;

            // Hardcode fallback values (You can change these later via JSON parsing)
            double oversoldLevel = 30;
            double overboughtLevel = 70;

            if (currentRSI < oversoldLevel)
            {
                if (latest.SMA50 is decimal sma50 &&
                    latest.Close < sma50)
                {
                    return null;
                }

                // Confidence formula: 75 + (30 - currentRSI)
                double confidence = Math.Min(100, 75 + (oversoldLevel - currentRSI));

                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.StrongBuy,
                    Price = latest.Close,
                    Confidence = confidence,
                    Source = "RSI (15m)",
                    Reason = $"RSI oversold at {currentRSI:F1}",
                    CandleTimestamp = latest.Timestamp
                };
            }

            if (currentRSI > overboughtLevel)
            {
                // Confidence formula: 75 + (currentRSI - 70)
                double confidence = Math.Min(100, 75 + (currentRSI - overboughtLevel));

                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.StrongSell,
                    Price = latest.Close,
                    Confidence = confidence,
                    Source = "RSI (15m)",
                    Reason = $"RSI overbought at {currentRSI:F1}",
                    CandleTimestamp = latest.Timestamp
                };
            }

            return null;
        }

        private Signal? AnalyzeMACDSignal(
            List<MarketData> data, MarketData latest)
        {
            if (data.Count < 2) return null;
            var previous = data[^2];

            if (latest.MACDLine.HasValue && previous.MACDLine.HasValue)
            {
                // MACD crossing above zero
                if (previous.MACDLine < 0 && latest.MACDLine > 0)
                {
                    return new Signal
                    {
                        Symbol = latest.Symbol,
                        Type = SignalType.Buy,
                        Price = latest.Close,
                        Confidence = 68,
                        Source = "MACD (15m)",
                        Reason = "MACD crossed above zero line",
                        CandleTimestamp = latest.Timestamp
                    };
                }

                // MACD crossing below zero
                if (previous.MACDLine > 0 && latest.MACDLine < 0)
                {
                    return new Signal
                    {
                        Symbol = latest.Symbol,
                        Type = SignalType.Sell,
                        Price = latest.Close,
                        Confidence = 68,
                        Source = "MACD (15m)",
                        Reason = "MACD crossed below zero line",
                        CandleTimestamp = latest.Timestamp
                    };
                }
            }

            return null;
        }

        private Signal? AnalyzeBollingerSignal(MarketData latest)
        {
            if (!latest.BollingerUpper.HasValue ||
                !latest.BollingerLower.HasValue) return null;

            if (latest.Close <= latest.BollingerLower.Value)
            {
                if (latest.SMA50 is decimal sma50 &&
                    latest.Close < sma50)
                {
                    return null;
                }

                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.Buy,
                    Price = latest.Close,
                    Confidence = 65,
                    Source = "Bollinger Bands (15m)",
                    Reason = "Price touched lower Bollinger Band",
                    CandleTimestamp = latest.Timestamp
                };
            }

            if (latest.Close >= latest.BollingerUpper.Value)
            {
                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.Sell,
                    Price = latest.Close,
                    Confidence = 65,
                    Source = "Bollinger Bands (15m)",
                    Reason = "Price touched upper Bollinger Band",
                    CandleTimestamp = latest.Timestamp
                };
            }

            return null;
        }

        private Signal? AnalyzeBollingerReversionSignal(MarketData latest)
        {
            if (latest.BollingerLower is decimal lowerBand &&
                latest.Close <= lowerBand)
            {
                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.StrongBuy,
                    Price = latest.Close,
                    Confidence = 80,
                    Source = "Bollinger Reversion (15m)",
                    Reason = "Price touched or crossed the lower Bollinger Band",
                    CandleTimestamp = latest.Timestamp
                };
            }

            if (latest.SMA20 is decimal sma20 &&
                latest.Close >= sma20)
            {
                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.Sell,
                    Price = latest.Close,
                    Confidence = 75,
                    Source = "Bollinger Reversion (15m)",
                    Reason = "Price returned to or crossed above the 20-period SMA",
                    CandleTimestamp = latest.Timestamp
                };
            }

            return null;
        }

        private Signal? AnalyzeConfluenceSignal(MarketData latest)
        {
            if (latest.RSI is decimal rsi && rsi > 75)
            {
                return new Signal
                {
                    Symbol = latest.Symbol,
                    Type = SignalType.Sell,
                    Price = latest.Close,
                    Confidence = 75,
                    Source = "Confluence (15m)",
                    Reason = $"RSI is overbought at {rsi:F1}",
                    CandleTimestamp = latest.Timestamp
                };
            }

            if (latest.MACDLine is decimal macdLine &&
                latest.MACDSignal is decimal macdSignal)
            {
                if (macdLine < macdSignal)
                {
                    return new Signal
                    {
                        Symbol = latest.Symbol,
                        Type = SignalType.Sell,
                        Price = latest.Close,
                        Confidence = 75,
                        Source = "Confluence (15m)",
                        Reason = "MACD is below its signal line",
                        CandleTimestamp = latest.Timestamp
                    };
                }

                if (macdLine > macdSignal &&
                    latest.RSI is decimal currentRsi &&
                    currentRsi > 50 && currentRsi < 70)
                {
                    return new Signal
                    {
                        Symbol = latest.Symbol,
                        Type = SignalType.Buy,
                        Price = latest.Close,
                        Confidence = 75,
                        Source = "Confluence (15m)",
                        Reason = $"MACD is above its signal line and RSI is {currentRsi:F1}",
                        CandleTimestamp = latest.Timestamp
                    };
                }
            }

            return null;
        }

        private Signal? AnalyzeVolumeBreakoutSignal(
            List<MarketData> data, MarketData latest)
        {
            const int lookback = 20;
            if (data.Count <= lookback)
                return null;

            var previousCandles = data
                .Skip(data.Count - lookback - 1)
                .Take(lookback)
                .ToList();
            var averageVolume = previousCandles.Average(candle => candle.Volume);
            var previousHigh = previousCandles.Max(candle => candle.High);
            var isAboveSma20 = latest.SMA20 is decimal sma20 &&
                latest.Close > sma20;
            var brokePreviousHigh = latest.Close > previousHigh;
            if (latest.Volume <= averageVolume * 1.5m ||
                (!isAboveSma20 && !brokePreviousHigh))
                return null;

            return new Signal
            {
                Symbol = latest.Symbol,
                Type = SignalType.StrongBuy,
                Price = latest.Close,
                Confidence = 80,
                Source = "Volume Breakout (15m)",
                Reason = brokePreviousHigh
                    ? "Price broke the prior 20-candle high on elevated volume"
                    : "Price closed above the 20-period SMA on elevated volume",
                CandleTimestamp = latest.Timestamp
            };
        }

        public async Task<List<Signal>> GetActiveSignalsAsync()
        {
            var allowedSymbols = GetAllowedSymbols();
            return await _context.Signals
                .Where(s => allowedSymbols.Contains(s.Symbol) &&
                    !s.IsExecuted &&
                    (s.ExpiresAt == null || s.ExpiresAt > DateTime.UtcNow))
                .OrderByDescending(s => s.Confidence)
                .ToListAsync();
        }

        public async Task<string> GetMarketRegimeAsync(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol))
            {
                throw new ArgumentException(
                    "A symbol is required to determine the market regime.",
                    nameof(symbol));
            }

            var latest = await _context.MarketData
                .Where(m => m.Symbol == symbol.Trim().ToUpperInvariant() &&
                    m.Timeframe == "1h" && m.IsClosed)
                .OrderByDescending(m => m.Timestamp)
                .FirstOrDefaultAsync();

            if (latest?.ADX is not decimal adx)
            {
                throw new InvalidOperationException(
                    $"No closed 1-hour candle with a calculated ADX was found for {symbol}.");
            }

            if (adx >= 25m)
                return "Trending";

            if (adx < 20m)
                return "Ranging";

            return "Choppy";
        }

        private string[] GetAllowedSymbols()
        {
            return (_configuration
                .GetSection("TradingBot:AllowedSymbols")
                .Get<string[]>() ?? new[] { "BTCUSDT", "ETHUSDT" })
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .Select(symbol => symbol.Trim().ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        public async Task<List<Signal>> GetSignalHistoryAsync(int count = 50)
        {
            return await _context.Signals
                .OrderByDescending(s => s.GeneratedAt)
                .Take(count)
                .ToListAsync();
        }

        public async Task<Signal?> GetLatestSignalAsync(string symbol)
        {
            return await _context.Signals
                .Where(s => s.Symbol == symbol)
                .OrderByDescending(s => s.GeneratedAt)
                .FirstOrDefaultAsync();
        }
    }
}
