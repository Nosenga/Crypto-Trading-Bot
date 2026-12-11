# ⚡ CryptoForge

**Part of the [TradeForge](https://github.com/Nosenga/TradeForge) family.** CryptoForge is a self-hosted, long-only spot crypto trading bot for Binance, built in C# on ASP.NET Core 8. It watches BTC and ETH, runs rule-based strategies on 1-hour and 15-minute candles, and places orders with exchange-side OCO stop loss and take profit. A web dashboard shows equity, signals, open positions and exactly why the bot is or isn't trading.

![TradeForge family](https://img.shields.io/badge/family-TradeForge-blueviolet)
![Status](https://img.shields.io/badge/status-testnet_validation-yellow)
![C#](https://img.shields.io/badge/C%23-.NET_8-blue)
![Tests](https://img.shields.io/badge/tests-170_passing-brightgreen)
![License](https://img.shields.io/badge/license-private-red)

> ⚠️ **No profit is promised or assumed.** The goal is to protect capital first, then find out whether any strategy has a real edge after fees and slippage. Run Paper mode or Binance Spot Testnet first, and only risk money you can afford to lose.

---

## 📋 Table of Contents

- [The TradeForge Family](#-the-tradeforge-family)
- [What is CryptoForge?](#-what-is-cryptoforge)
- [Features](#-features)
- [Tech Stack](#️-tech-stack)
- [Architecture](#️-architecture)
- [Project Structure](#-project-structure)
- [Getting Started](#-getting-started)
- [Configuration & Secrets](#-configuration--secrets)
- [Modes of Operation](#️-modes-of-operation)
- [Endpoints](#-endpoints)
- [Strategies](#-strategies)
- [Current Status & Results](#-current-status--results)
- [Roadmap](#️-roadmap)
- [Security Notes](#-security-notes)

---

## 🧩 The TradeForge Family

CryptoForge is one of four projects in the **TradeForge** environment. Each lives in its own repo and runs on its own, but they share a look (the TradeForge theme), the same safety rule (paper, demo or testnet before any real money) and the same honesty rule (a win rate is only shown if a real backtest produced it). [TradeForge](https://github.com/Nosenga/TradeForge) is the umbrella platform and its README describes how they fit together.

| Project | Role | Markets | Stack | Local address | Status |
|---|---|---|---|---|---|
| [**TradeForge**](https://github.com/Nosenga/TradeForge) | Umbrella platform: bots, signals, backtesting, Learn | Forex, gold, BTC (MT5 or Twelve Data) | FastAPI + React + Supabase | API `:8001`, UI `:5173` | Paper and MT5 demo bots |
| [**SignalForge**](https://github.com/Nosenga/SignalForge) | Signals you copy into MetaTrader by hand | XAUUSD, EURUSD, USDJPY | FastAPI + SQLite | `:8000` | Live signals + Telegram alerts |
| [**ScalpForge**](https://github.com/Nosenga/ScalpForge) | Scalping bot for MT5 | Forex, gold, BTC (MT5 demo) | Python + MetaTrader5 | `:8765` | Watch-only: backtest found no edge |
| [**CryptoForge**](https://github.com/Nosenga/CryptoForge) | Binance Spot bot with exchange-side OCO | BTCUSDT, ETHUSDT | ASP.NET Core 8 + SQLite | `:5021` | Testnet validation, edge not proven |

📍 **You are here: CryptoForge.** Every project has its own port, so all four can run at once on one PC.

---

## 🎯 What is CryptoForge?

TradeForge is the umbrella, multi-asset platform. SignalForge generates forex signals you take by hand. CryptoForge is the one that **executes**: it trades Binance Spot on its own, inside hard safety limits.

It:

- **Streams** live BTCUSDT and ETHUSDT prices from Binance and pushes them to the dashboard over SignalR
- **Detects** the market regime (trending or ranging) with ADX, and pauses strategies that don't fit
- **Generates** signals from MA, RSI, MACD, Bollinger, confluence, volume-breakout and micro-target strategies
- **Gates** entries on the 1H trend, a price drift check, the news sentiment veto, the daily trade cap and the kill switch
- **Places** a market entry, then an OCO (stop loss + take profit) on Binance for every live position
- **Reconciles** with the exchange on startup and refuses to trade if open positions can't be verified
- **Records** every trade, signal, fill, equity snapshot and rejection reason in SQLite

Built so the bot can watch the market and you only have to watch the bot.

---

## ✨ Features

### 🧠 Signals & Market Regime
- **Regime engine**: ADX decides "Trending" or "Ranging" every hour; mean-reversion strategies pause in trends and trend-followers pause in ranges
- **Multi-timeframe**: 1H trend filter (SMA50) with 15m execution
- **Signal expiry**: 15m signals expire at candle open + 30 minutes; 1H signals at generation + 60 minutes
- **Deduplication**: one signal per strategy, symbol, candle and signal type
- **News sentiment**: CoinTelegraph RSS is scored every 15 minutes, with an optional veto on buys during bearish news

### 🛡️ Safety & Risk
- **Kill switch** and **arm/disarm** from the Admin page; disarmed entries are recorded as `SHADOW_MODE` and never sent
- **Daily loss limit** (3%) and **max drawdown** (10%) auto-disarm trading
- **Price drift guard**: rejects a trade if the live price moved 0.5% from the signal price
- **Pending-first orders**: trades are saved as `Pending` before hitting the exchange, so a dropped response can't create a ghost trade
- **Native OCO protection**: quantity rounded down to the exchange step size, min-notional checked, emergency close if the OCO is refused
- **Startup reconciliation gate**: fails closed if positions on Binance can't be verified; imported positions must be confirmed by the operator
- **Concurrency**: `SemaphoreSlim` on trade paths and a `RowVersion` token on the portfolio
- **Live gate**: real-money mode needs `LiveTradingAcknowledged` from user-secrets or an environment variable, never from `appsettings.json`

### 🖥️ Dashboard (TradeForge theme)
- **Overview**: equity, unrealized P&L, win rate, equity chart (1W / 1M / ALL), live prices, active signals with confidence bars
- **System Reasoning**: why the bot is or isn't trading, plus the last 3 signals and whether they executed
- **Strategies**: pause, activate, create and delete strategies
- **Backtests**: run a strategy over a date range and see return, win rate, drawdown and Sharpe
- **Trading & History**: manual orders, position sizer, open positions with close/verify buttons, last 20 trades
- **Admin**: safety status, arm/disarm, kill switch
- **Mode strip** on every page shows PAPER, TESTNET or LIVE; `Ctrl K` opens a page switcher

### 🧪 Tests
- **170 xUnit tests** covering order recovery, OCO safety, quantity rounding, fees, concurrency, daily caps and pauses, regime flips, signal expiry, migrations, news veto and dashboard reasoning

---

## 🛠️ Tech Stack

| Technology | Purpose |
|------------|---------|
| **C# / .NET 8** | Core language and runtime |
| **ASP.NET Core MVC + Razor** | Web app, server-rendered pages |
| **Entity Framework Core 8 + SQLite** | Trades, signals, strategies, portfolio, equity (WAL mode) |
| **Binance.Net 8.6** | Binance Spot REST + market data (Testnet and Mainnet) |
| **SignalR** | Live price updates to the browser |
| **Cookie auth + BCrypt** | Single admin login |
| **TradeForge theme (plain CSS)** | `tradeforge.css` over Bootstrap 5.3: glass cards, blue→purple gradient, Inter + Space Mono |
| **Vanilla JS** | Equity chart (SVG), command palette, decorative candle background |
| **xUnit** | Test suite |

---

## 🏗️ Architecture

```
┌──────────────────────────────────────────────────────────────┐
│              RAZOR UI  (Views/ + wwwroot/css, js)             │
│  Overview | Strategies | Backtests | Trading | Admin          │
└──────────────┬──────────────────────────────▲────────────────┘
               │ HTTP (cookie auth)           │ SignalR /tradingHub
               ▼                              │ "MarketUpdate"
┌──────────────────────────────────────────────────────────────┐
│                 ASP.NET CORE 8 (Program.cs)                  │
│                                                              │
│  ┌────────────────┐  ┌──────────────────┐  ┌──────────────┐  │
│  │ LivePrice      │─▶│ SignalService    │─▶│ TradingBot   │  │
│  │ Service (5 s)  │  │ strategies, MTF, │  │ Service      │  │
│  └────────────────┘  │ dedupe, expiry   │  │ gates, OCO,  │  │
│                      └──────────────────┘  │ pending-first│  │
│  ┌────────────────┐  ┌──────────────────┐  └──────┬───────┘  │
│  │ RegimeManager  │  │ Safety Service   │         │          │
│  │ (ADX, hourly)  │  │ kill switch, arm │         │          │
│  ├────────────────┤  ├──────────────────┤  ┌──────▼───────┐  │
│  │ NewsWorker     │  │ Reconciliation   │  │ IBroker      │  │
│  │ (RSS, 15 min)  │  │ Gate + retry     │  │ Binance or   │  │
│  ├────────────────┤  └──────────────────┘  │ Paper broker │  │
│  │ StopLoss       │                        └──────┬───────┘  │
│  │ Monitor (5 s)  │                               │          │
│  └────────────────┘                               │          │
└────────────────┬──────────────────────────────────┼──────────┘
                 ▼                                  ▼
          ┌──────────────┐                ┌──────────────────┐
          │ SQLite       │                │ Binance Spot     │
          │ tradingbot.db│                │ Testnet/Mainnet  │
          └──────────────┘                └──────────────────┘
```

---

## 📂 Project Structure

```
CryptoForge/                   # local folder: Trading_Bot_Website
├── Program.cs                 # DI, live gate, startup reconciliation, pipeline
├── Controllers/               # Account, Admin, Backtest, Dashboard, Strategy, Trading
├── Core/Interfaces/           # IBrokerClient, IPriceFeed
├── Data/AppDbContext.cs       # EF Core model + seed (portfolio, strategies)
├── Hubs/TradingHub.cs         # SignalR hub (/tradingHub)
├── Migrations/                # EF Core migrations
├── Models/                    # Trade, Signal, Strategy, Portfolio, MarketData, ...
├── Services/
│   ├── TradingBotService.cs   # Entry/exit flow, gates, OCO, pending resolver
│   ├── SignalService.cs       # Strategy signals, MTF filter, expiry
│   ├── BinanceBroker.cs       # Binance orders, OCO, step size, backoff
│   ├── PaperBroker.cs         # Simulated fills on real prices
│   ├── MarketDataService.cs   # Candles + indicators (SMA, RSI, MACD, BB, ATR, ADX)
│   ├── BacktestService.cs     # Historical simulation
│   ├── ReconciliationGate.cs  # Fail-closed startup check + retry worker
│   ├── LivePriceService.cs    # Price stream → SignalR
│   ├── RegimeManagerWorker.cs # ADX regime + strategy auto-pause
│   ├── NewsService/Worker.cs  # CoinTelegraph RSS sentiment
│   ├── StopLossMonitorWorker.cs
│   └── SafetyService.cs       # In-memory kill switch / armed state
├── ViewModels/
├── Views/                     # Razor pages + Shared/_Layout.cshtml
├── wwwroot/
│   ├── css/obsidian.css       # Base layout (grid, panels, palette, toast)
│   ├── css/tradeforge.css     # TradeForge theme layer (loaded last)
│   ├── js/obsidian.js         # Background canvas, SignalR prices, Ctrl K palette
│   ├── js/dashboard.js        # Equity chart
│   └── logo.svg
├── Tools/PasswordHasher.cs    # BCrypt hash helper for the admin password
├── Trading_Bot_Website.Tests/ # xUnit tests
├── appsettings.example.json
├── RELEASE_NOTES.md           # Test totals, runbook, soak-run log
└── README.md
```

---

## 🚀 Getting Started

### Prerequisites

- **.NET 8 SDK** (Windows)
- **EF Core tools**: `dotnet tool install --global dotnet-ef`
- A **Binance Spot Testnet** API key: https://testnet.binance.vision/

### Setup (Windows PowerShell)

```powershell
git clone https://github.com/Nosenga/CryptoForge.git
cd CryptoForge

# Config (appsettings.json is gitignored)
copy appsettings.example.json appsettings.json

# Secrets live in user-secrets, never in the repo
dotnet user-secrets set "TradingBot:Binance:ApiKey" "<testnet-api-key>"
dotnet user-secrets set "TradingBot:Binance:ApiSecret" "<testnet-api-secret>"
dotnet user-secrets set "Admin:PasswordHash" "<bcrypt-hash>"

# Database (back up tradingbot.db first if you already have one)
dotnet ef database update

# Run, appending to the log so restarts don't erase it
dotnet run >> bot_run.log
```

Open **http://localhost:5021** and sign in as `admin`. Port 5021 doesn't clash with the rest of the family (8000, 8001, 8765), so all of them can run together.

> The app refuses to start without `Admin:PasswordHash`. Make one with `TradingBot.Tools.PasswordHasher.Hash("your-password")`.

### Run the tests

```powershell
dotnet test Trading_Bot_Website.Tests\Trading_Bot_Website.Tests.csproj --no-restore
```

---

## 🔧 Configuration & Secrets

### `appsettings.json` (copy of `appsettings.example.json`)

```jsonc
"TradingBot": {
  "Mode": "Paper",                     // Paper | Live
  "AllowedSymbols": [ "BTCUSDT", "ETHUSDT" ],
  "News": { "EnforceVeto": false },
  "Safety": {
    "KillSwitch": false,
    "RefuseLiveIfNotAcknowledged": true,
    "LiveTradingAcknowledged": false    // keep false here; see below
  },
  "RiskManagement": { "DailyLossLimitPercent": 3.0, "MaxDrawdownLimitPercent": 10.0 },
  "MicroTargetMode": { "Enabled": true, "TargetProfitPercent": 0.5, "MaxDailyTrades": 5 },
  "Binance": { "EnableLiveOrders": false, "UseTestnet": true },
  "MaxOpenPositions": 10,
  "DefaultStopLossPercent": 2.0,
  "DefaultTakeProfitPercent": 5.0,
  "RiskPerTradePercent": 1.0,
  "MaxPositionSize": 1000
}
```

### User-secrets / environment variables

| Key | Where | Purpose |
|-----|-------|---------|
| `TradingBot:Binance:ApiKey` | user-secrets | Binance API key |
| `TradingBot:Binance:ApiSecret` | user-secrets | Binance API secret |
| `Admin:PasswordHash` | user-secrets | BCrypt hash of the admin password (required) |
| `TradingBot__Safety__LiveTradingAcknowledged` | env var or user-secrets | Must be `true` for Live mode to start |

---

## ⚙️ Modes of Operation

| Mode | Settings | What happens |
|------|----------|--------------|
| **Paper** | `Mode: Paper` | Simulated fills on real Binance prices |
| **Testnet** | `Mode: Live`, `UseTestnet: true` | Real API calls with fake coins. Tests API behaviour, **not** strategy profit (testnet prices are synthetic) |
| **Mainnet** | `Mode: Live`, `UseTestnet: false`, `EnableLiveOrders: true` + acknowledgement | **Real money** |

> **Arming does not survive a restart.** Every start is disarmed, and entries are recorded as `SHADOW_MODE` until you re-arm on the Admin page.

---

## 📡 Endpoints

All pages except login need the admin cookie. Every POST is antiforgery-validated.

### Pages

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/` or `/Dashboard` | Overview |
| GET | `/Strategy` | Strategy list |
| GET/POST | `/Strategy/Create` | New strategy |
| POST | `/Strategy/ToggleStatus` | Pause / activate (`id`) |
| POST | `/Strategy/Delete` | Delete (`id`) |
| GET | `/Strategy/Details/{id}` | Strategy details |
| GET | `/Backtest` | Backtest form + history |
| POST | `/Backtest/Run` | Run a backtest |
| GET | `/Backtest/Results/{id}` | Backtest results |
| GET | `/Trading` | Order form, open positions, history |
| POST | `/Trading/Execute` | Place a manual order |
| POST | `/Trading/CloseTrade` | Close a position (`id`) |
| POST | `/Trading/VerifyImport` | Confirm an imported position's entry price |
| GET | `/Trading/GetPrice?symbol=BTCUSDT` | Latest price (JSON) |

### Admin & Account

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/Admin` | Safety status |
| POST | `/Admin/Arm` · `/Admin/Disarm` | Arm or disarm trading |
| POST | `/Admin/Activate` · `/Admin/Deactivate` | Kill switch on / off |
| GET/POST | `/Account/Login` | Sign in |
| POST | `/Account/Logout` | Sign out |

### SignalR — `/tradingHub` (authenticated)

| Direction | Name | Description |
|-----------|------|-------------|
| Server → client | `MarketUpdate` | `{ "BTCUSDT": 48688.94, ... }` every few seconds |
| Client → server | `SubscribeSymbol(symbol)` / `UnsubscribeSymbol(symbol)` | Allowed symbols only |
| Client → server | `GetLatestPrice(symbol)` | Replies with `PriceUpdate` |

---

## 📈 Strategies

| Strategy | Type | Idea |
|----------|------|------|
| MA Crossover 20/50 | Trend | Fast MA crosses the slow MA |
| MACD Crossover | Trend | MACD crosses its signal line |
| RSI Overbought/Oversold | Mean reversion | Buy oversold RSI |
| Bollinger Reversion | Mean reversion | Buy a close back inside the lower band |
| Confluence Swing | Confluence | MACD and RSI agree |
| Volume Breakout | Momentum | Breakout on above-average volume |
| Micro-Target Scalper | Scalp (15m) | Targets +0.5% net of fees: `(1 + fee) × (1 + target) / (1 − fee)` |

Long-only: a "sell" signal closes a position, it never opens a short.

---

## 🧪 Current Status & Results

Honest numbers only:

- **Tests:** 170 passed, 0 failed, 0 skipped (2026-12-10, `dotnet test`, .NET 8.0.20).
- **Audit:** items 1 to 5, P3, P4, P5, P6 and the startup reconciliation gate are done.
- **Testnet soak run (started 2026-12-10):** only Micro-Target Scalper is enabled. The first Testnet trade (#6) lost about $0.20, mostly fees, and exposed the OCO rounding bug that Item P6 fixed. Testnet verification of P6 is still outstanding.
- **Strategy edge:** **not proven yet.** No strategy has a measured profit on real exchange data. Earlier shadow-mode trades (#1 to #5) were simulated and are excluded.

See [`RELEASE_NOTES.md`](RELEASE_NOTES.md) for the full run log.

---

## 🗺️ Roadmap

```
[x] Phase 1: Core bot — Binance Spot, Paper/Live brokers, SQLite, MVC dashboard
[x] Phase 2: Strategies — MA, RSI, MACD, Bollinger, Confluence, Volume, Micro-Target
[x] Phase 3: Regime engine — ADX trend/range detection + strategy auto-pause
[x] Phase 4: Safety — kill switch, daily loss, drawdown, drift guard, live gate
[x] Phase 5: Exchange safety — pending-first orders, native OCO, reconciliation gate
[x] Phase 6: Audit fixes — concurrency, fees, signal expiry, OCO rounding (P6)
[x] Phase 7: TradeForge look — dashboard restyled with the shared theme
[ ] Phase 8: Testnet soak — verify P6 on Testnet, 24 h clean run
[ ] Phase 9: Evidence — walk-forward backtests on real data before any mainnet money
[ ] Phase 10: Exchange-side trailing stops — cancel/replace OCO as price moves
[ ] Phase 11: Telegram alerts + /arm, /disarm, /status
[ ] Phase 12: AI agents — LLM news analyst, risk agent, smarter execution
[ ] Phase 13: TradeForge integration + Docker / cloud deployment
```

---

## 🔒 Security Notes

- `appsettings.json`, `tradingbot.db` and logs are gitignored
- API keys and the admin hash live in .NET user-secrets, never in the repo
- Live trading needs an acknowledgement from user-secrets or an environment variable; `appsettings.json` can't enable it
- Single admin account, BCrypt password, HttpOnly secure cookie, antiforgery on every POST
- `AllowedHosts` is localhost only. Don't expose it to the internet without HTTPS and stronger auth
- Back up `tradingbot.db` before any migration

---

## 📝 License

Private - Personal Project

---

### Built because I am way too lazy to be physically analyzing the market all the GAWD DAMN TIME ✌️🫩 by Godfrey Nosenga

**The TradeForge family:** [TradeForge](https://github.com/Nosenga/TradeForge) · [SignalForge](https://github.com/Nosenga/SignalForge) · [ScalpForge](https://github.com/Nosenga/ScalpForge) · [CryptoForge](https://github.com/Nosenga/CryptoForge)

**Last Updated**: 2026-12-11
