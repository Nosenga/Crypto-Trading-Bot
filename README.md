# ⚡ CryptoForge

![TradeForge Ecosystem](https://img.shields.io/badge/Ecosystem-TradeForge-blueviolet)
![Status](https://img.shields.io/badge/status-production_ready-brightgreen)
![C#](https://img.shields.io/badge/C%23-.NET_8-blue)
![License](https://img.shields.io/badge/license-private-red)

**CryptoForge** is the dedicated C#/.NET 8 execution engine powering the **Spot Crypto** division of the broader **TradeForge** ecosystem.

While the main TradeForge platform handles multi-asset market analysis, Forex, and the React/FastAPI web interface, CryptoForge is a specialized, long-only spot trading bot designed for strict safety, mathematical accuracy, and institutional-grade risk management.

It features a custom "Obsidian" cyberpunk UI, native Binance OCO (One-Cancels-the-Other) order management, automated network recovery, and a multi-timeframe intelligence engine.

> *⚠️ **Disclaimer:** Live trading carries financial risk. Use Paper mode or Binance Spot Testnet while configuring and validating the system.*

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

### 🧠 Multi-Timeframe Intelligence & Regime Detection
*   **Market Regime Engine**: Uses ADX (Average Directional Index) to automatically detect if the market is "Trending" or "Ranging".
*   **Auto-Switching Strategies**: Automatically pauses Mean-Reversion strategies during trends, and Trend-Following strategies during ranging markets.
*   **1H Macro + 15m Micro**: Gates execution on the 1H trend (SMA50) but drops to the 15m chart for precise, faster entries.

### 🛡️ Safety & Risk Management
*   **Kill Switch & Shadow Mode**: Immediately halts trading or logs intended trades without sending orders to the exchange.
*   **Daily Loss & Drawdown Limits**: Auto-disarms trading when configured equity thresholds are reached.
*   **Race Condition Protection**: Database concurrency tokens and semaphore locking protect portfolio updates.
*   **Native OCO Stops**: Places One-Cancels-the-Other orders directly on Binance for live positions.
*   **Pending Order Resolver**: Reconciles "ghost trades" caused by uncertain network responses.
*   **Price Drift Guard**: Rejects trades if the live price moves 0.5% away from the signal generation price.

### 📊 Strategy Arsenal
*   **Macro Trend Following**: MA Crossover, MACD Crossover.
*   **Mean Reversion**: RSI Overbought/Oversold, Bollinger Band Reversion.
*   **Confluence**: MACD + RSI agreement.
*   **Micro-Target Scalper**: A dedicated 15m high-frequency mode that targets a strict 0.5% profit per trade, bypassing the macro trend filter.

### 🎨 Obsidian UI
*   Data-dense dark mode interface with animated canvas backgrounds.
*   Real-time price updates via SignalR.
*   **System Reasoning Panel**: Tells you exactly *why* the bot is or isn't trading.
*   **News Sentiment Engine**: Parses CoinTelegraph RSS feeds and vetoes buys during highly bearish news.

---

## 🏗️ Ecosystem Architecture

TradeForge is split into specialized engines:
1.  **TradeForge Core (Python/React)**: Multi-asset scanning, Forex analysis, and the primary web dashboard.
2.  **CryptoForge (C#/.NET 8)**: *This repository.* The high-performance execution engine for Binance Spot, built for strict type safety, Entity Framework, and high-concurrency execution.

---

## 🛠️ Technology Stack
*   **Backend**: C#, .NET 8, ASP.NET Core MVC
*   **Database**: SQLite via Entity Framework Core
*   **Exchange API**: Binance.Net (Testnet and Mainnet support)
*   **Frontend**: HTML5, Custom Obsidian CSS, Vanilla JS, Chart.js
*   **Testing**: xUnit (60+ tests covering order recovery, concurrency, culture parsing, indicators, and strategy logic)

---

## 🚦 How to Run

1. **Clone the repository**:
   ```sh
   git clone https://github.com/Nosenga/CryptoForge.git
   cd CryptoForge
   ```

2. **Configure the application**:
- Copy `appsettings.example.json` to `appsettings.json`.
- Store API credentials and the admin password hash in .NET user-secrets.

3. **Initialize user-secrets**:
   ```sh
   dotnet user-secrets init
   dotnet user-secrets set "TradingBot:Binance:ApiKey" "<testnet-api-key>"
   dotnet user-secrets set "TradingBot:Binance:ApiSecret" "<testnet-api-secret>"
   dotnet user-secrets set "Admin:PasswordHash" "<bcrypt-hash>"
   ```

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

- `"Mode": "Paper"`: Simulates fills using real Binance market prices.
- `"Mode": "Live"`, `"UseTestnet": true`: Sends orders to Binance Spot Testnet (Fake coins).
- `"Mode": "Live"`, `"UseTestnet": false`: Routes orders to Binance Mainnet. **This trades real money.**

---

## 🗺️ V2 Roadmap: The Agentic Era
V2 transforms CryptoForge from a rule-based system into an **Agentic Trading Platform** powered by AI.

### 1. The AI Agent Architecture

- **The Analyst Agent**: Uses an LLM to read news articles and assign a volatility-weighted confidence score.
- **The Risk Agent**: Constantly monitors portfolio correlation and macro-market conditions, capable of triggering the Kill Switch autonomously.
- **The Executor Agent**: Optimizes order execution by splitting large trades into limit orders to minimize slippage.

### 2. Exchange-Side Trailing Stops
Dynamically Cancel and Replace the actual OCO orders on Binance as the price moves, ensuring profits are protected even if the bot goes offline.

### 3. Telegram Alerts & Remote Control

- Real-time notifications for trade executions and risk limits.
- Interactive commands: `/arm`, `/disarm`, `/status`.

### 4. Advanced Backtesting

- Implement Walk-Forward Analysis to prevent overfitting.
- Run Monte Carlo simulations for randomized historical price paths.

---
*Built with passion, deep-seeking, and a lot of coffee. We ball.* 🏀🚀
