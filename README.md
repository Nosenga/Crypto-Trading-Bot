# 🤖 TradeForge: TradingBot Pro (Spot Crypto Engine)

![TradeForge Ecosystem](https://img.shields.io/badge/Ecosystem-TradeForge-blueviolet)
![Status](https://img.shields.io/badge/status-production_ready-brightgreen)
![C#](https://img.shields.io/badge/C%23-.NET_8-blue)
![License](https://img.shields.io/badge/license-private-red)

**TradingBot Pro** is the dedicated C#/.NET 8 execution engine powering the **Spot Crypto** division of the broader **TradeForge** ecosystem.

While the main TradeForge platform handles multi-asset market analysis, Forex/Crypto macro analysis, and the React/FastAPI web interface, this sub-project is a specialized, long-only spot trading bot designed for strict safety, mathematical accuracy, and risk management.

It features a custom "Obsidian" cyberpunk UI, native Binance OCO (One-Cancels-the-Other) order management, and automated recovery for network failures.

> ⚠️ **Disclaimer:** The platform includes controls for portfolio concurrency, exchange-order recovery, and risk limits. Live trading carries financial risk; use Paper mode or Binance Spot Testnet while configuring and validating the system.

---

## 📋 Table of Contents

- [Key Features](#-key-features)
- [Ecosystem Architecture](#-ecosystem-architecture)
- [Technology Stack](#-technology-stack)
- [How to Run](#-how-to-run)
- [Modes of Operation](#-modes-of-operation)
- [V2 Roadmap: The Agentic Era](#-v2-roadmap-the-agentic-era)

---

## 🚀 Key Features

### 🛡️ Safety & Risk Management

* **Kill Switch**: Immediately halts all trading operations.
* **Shadow Mode**: Logs intended trades without sending orders to the exchange (Paper trading against live data).
* **Daily Loss & Drawdown Limits**: Auto-disarms trading when configured equity thresholds are reached.
* **Race Condition Protection**: Database concurrency tokens and semaphore locking protect portfolio updates.
* **Native OCO Stop-Loss**: Places One-Cancels-the-Other orders directly on Binance for live positions.
* **Pending Order Resolver**: Reconciles "ghost trades" caused by uncertain network or exchange responses.

### 📊 Real Data & Backtesting

* **Binance Klines**: Fetches live and historical market data directly from Binance.
* **Closed Candle Signals**: Live indicators and signals strictly use closed 15-minute candles to avoid acting on incomplete data.
* **Honest Backtester**: Models 0.1% fees, slippage, and intrabar stop-loss/take-profit execution.
* **News Sentiment Engine**: Fetches crypto news via RSS and scores sentiment from `-1.0` to `+1.0`. News veto enforcement is configurable and defaults to log-only mode.

### 🧠 Multi-Strategy Engine

* **Trend Following**: Moving Average Crossover, MACD Crossover.
* **Mean Reversion**: RSI Overbought/Oversold, Bollinger Bands Reversion.
* **Confluence & Volume**: MACD+RSI Confluence, Volume Breakout.
* **ATR Trailing Stops**: Tightens local stop-loss values using Average True Range.

### 🎨 Obsidian UI

* Custom, data-dense dark mode interface.
* Real-time price updates via SignalR.
* Command Palette (`Ctrl+K`), interactive background charts, and responsive grid layouts.

---

## 🏗️ Ecosystem Architecture

TradeForge is split into two specialized engines to play to the strengths of different tech stacks:

1. **TradeForge Core (Python/React)**: Handles multi-asset scanning, Forex/Crypto macro analysis, user authentication, and the primary web dashboard.
2. **TradingBot Pro (C#/.NET 8)**: *This repository.* Acts as the execution engine for Binance Spot, using .NET for strict type safety, Entity Framework database migrations, and concurrent execution.

---

## 🛠️ Technology Stack

* **Backend**: C#, .NET 8, ASP.NET Core MVC
* **Database**: SQLite via Entity Framework Core
* **Exchange API**: Binance.Net (Testnet and Mainnet support)
* **Frontend**: HTML5, custom Obsidian CSS, vanilla JavaScript, Chart.js
* **Testing**: xUnit (34+ tests covering order recovery, concurrency, indicators, and strategy logic)

---

## 🚦 How to Run

1. **Clone the repository**:
   ```sh
   git clone https://github.com/Nosenga/Crypto-Trading-Bot.git
   cd Crypto-Trading-Bot
   ```
2. **Configure the application**:
   * Copy `appsettings.example.json` to `appsettings.json`.
   * The example configuration defaults to Paper mode, BTCUSDT and ETHUSDT, and Binance Testnet.
   * Store API credentials and the admin password hash in .NET user-secrets rather than committing them to source control.
3. **Initialize user-secrets** (once per project):
   ```sh
   dotnet user-secrets init
   dotnet user-secrets set "TradingBot:Binance:ApiKey" "<testnet-api-key>"
   dotnet user-secrets set "TradingBot:Binance:ApiSecret" "<testnet-api-secret>"
   dotnet user-secrets set "Admin:PasswordHash" "<bcrypt-hash>"
   ```

   The application will refuse to start if `Admin:PasswordHash` is empty. Generate the BCrypt hash locally; do not store plaintext passwords or credentials in source control.
4. **Apply database migrations**:
   ```sh
   dotnet ef database update
   ```
5. **Run the application**:
   ```sh
   dotnet run
   ```
6. **Access the UI** at [http://localhost:5021](http://localhost:5021/).

---

## ⚙️ Modes of Operation

* `"Mode": "Paper"`: Simulates fills using real Binance market prices. Binance trading API keys are not required.
* `"Mode": "Live"`, `"UseTestnet": true`: Sends orders to Binance Spot Testnet (fake coins, real API).
* `"Mode": "Live"`, `"UseTestnet": false`: Routes orders to Binance Mainnet. Real orders additionally require `EnableLiveOrders` and `LiveTradingAcknowledged` to be explicitly enabled in config. **This trades real money.**

Keep `EnableLiveOrders` disabled unless you have deliberately reviewed the configuration and tested the bot in Paper mode and on Testnet. Never commit API keys, API secrets, or password hashes.

---

## 🗺️ V2 Roadmap: The Agentic Era

V2 is focused on transforming this execution engine into an **Agentic Trading Platform** powered by AI, integrating deeper into the TradeForge ecosystem.

### 1. The AI Agent Architecture (The "Brain")

We will replace the hardcoded rule-based logic with a multi-agent system:

* **The Analyst Agent**: Uses an LLM (like Gemini Flash or Llama 3) to read full news articles, parse sentiment nuance, and assign a volatility-weighted confidence score.
* **The Strategy Agent**: Receives Technical Analysis (TA) from the bot and Fundamental Analysis (FA) from the Analyst Agent, then makes a reasoned trade decision (e.g., *"RSI says buy, but the SEC just sued Binance; I will veto"*).
* **The Executor Agent**: Optimizes order execution by splitting large trades into limit orders to minimize slippage.
* **The Risk Agent**: Constantly monitors portfolio correlation and macro-market conditions, capable of triggering the Kill Switch autonomously.

### 2. Exchange-Side Trailing Stops

Currently, the bot tracks trailing stops locally in the SQLite database. In V2, the bot will dynamically Cancel and Replace (Cancel-Replace) the actual OCO orders on Binance as the price moves, ensuring the exchange protects the profits even if the bot goes offline.

### 3. Telegram Alerts & Remote Control

* Real-time Telegram notifications for trade executions, Daily Loss limits hit, and pending-order recovery.
* An interactive Telegram bot to type `/arm`, `/disarm`, or `/status` remotely.

### 4. Advanced Backtesting (Walk-Forward & Monte Carlo)

* Implement Walk-Forward Analysis to prevent overfitting.
* Run Monte Carlo simulations to test how the strategy handles randomized historical price paths.

### 5. Dockerization & Cloud Deployment

* Provide a `Dockerfile` and `docker-compose.yml` for one-click deployment to a $5/month DigitalOcean droplet or AWS EC2 instance.
* Migrate from SQLite to PostgreSQL to share the same database infrastructure as the core TradeForge platform.

---

*Built with passion, deep-seeking, and a lot of coffee. We ball.* 🏀🚀
