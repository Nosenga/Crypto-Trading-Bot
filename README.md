# 🤖 TradingBot Pro: Institutional-Grade Crypto Trading Platform

TradingBot Pro is a long-only spot trading bot built on ASP.NET Core 8. It focuses on **safety, mathematical accuracy, and risk management**, with a custom "Obsidian" cyberpunk UI.

The platform includes controls for portfolio concurrency, exchange-order recovery, and risk limits. Live trading carries financial risk; use Paper mode or Binance Spot Testnet while configuring and validating the system.

## 🚀 Key Features

### 🛡️ Safety & Risk Management (Phases 0-5)
* **Kill Switch**: Immediately halts trading operations.
* **Shadow Mode**: Logs intended trades without sending orders to the exchange.
* **Daily Loss & Drawdown Limits**: Disarms trading when configured equity thresholds are reached.
* **Race Condition Protection**: Database concurrency tokens and synchronization protect portfolio updates.
* **OCO Stop-Loss**: Uses native One-Cancels-the-Other orders on Binance for live positions.
* **Pending Order Resolver**: Reconciles pending trades after uncertain network or exchange responses.

### 📊 Real Data & Backtesting (Phases 2-4)
* **Binance Klines**: Fetches live and historical market data from Binance.
* **Closed Candle Signals**: Live indicators and signals use closed 15-minute candles to avoid acting on incomplete data.
* **Backtester**: Models 0.1% fees, slippage, and intrabar stop-loss/take-profit execution.
* **News Sentiment Engine**: Fetches crypto news via RSS and scores sentiment from -1.0 to +1.0. News veto enforcement is configurable and defaults to log-only mode.

### 🧠 Multi-Strategy Engine
* **Trend Following**: Moving Average Crossover and MACD.
* **Mean Reversion**: RSI Overbought/Oversold, Bollinger Bands, and Bollinger Band Reversion.
* **Confluence & Volume**: MACD+RSI Confluence and Volume Breakout.
* **ATR Trailing Stops**: Tightens local stop-loss values using Average True Range. The current implementation does not replace the live Binance OCO order when a trailing stop changes.

### 🎨 Obsidian UI (Phase 6)
* Custom, data-dense dark mode interface.
* Real-time price updates via SignalR.
* Command Palette (Ctrl+K), interactive charts, and responsive grid layouts.

## 🛠️ Technology Stack
* **Backend**: C#, .NET 8, ASP.NET Core MVC
* **Database**: SQLite via Entity Framework Core
* **Exchange API**: Binance.Net (Testnet and Mainnet support)
* **Frontend**: HTML5, custom Obsidian CSS, vanilla JavaScript, and Chart.js
* **Testing**: xUnit (26+ tests covering order recovery, concurrency, indicators, and strategy logic)

## 🚦 How to Run

1. **Clone the repository**:
   ```sh
   git clone https://github.com/Nosenga/Crypto-Trading-Bot.git
   cd Crypto-Trading-Bot
   ```
2. **Configure the application**:
   * Copy `appsettings.example.json` to `appsettings.json`.
   * The example configuration uses Paper mode, BTCUSDT and ETHUSDT, and Binance Testnet.
   * Store API credentials and the admin password hash in .NET user-secrets rather than committing them to source control.
3. **Initialize user-secrets** (once per project):
   ```sh
   dotnet user-secrets init
   dotnet user-secrets set "TradingBot:Binance:ApiKey" "<testnet-api-key>"
   dotnet user-secrets set "TradingBot:Binance:ApiSecret" "<testnet-api-secret>"
   dotnet user-secrets set "Admin:PasswordHash" "<bcrypt-hash>"
   ```
   Generate the BCrypt hash locally with `TradingBot.Tools.PasswordHasher.Hash(plaintext)` using a local C# runner. The application refuses to start if `Admin:PasswordHash` is empty.
4. **Apply database migrations**:
   ```sh
   dotnet ef database update
   ```
5. **Run the application**:
   ```sh
   dotnet run
   ```
6. **Access the UI** at [http://localhost:5021](http://localhost:5021).

### Modes of Operation
* `"Mode": "Paper"`: Simulates fills using real Binance market prices. Binance trading API keys are not required.
* `"Mode": "Live"`, `"UseTestnet": true`: Sends orders to Binance Spot Testnet.
* `"Mode": "Live"`, `"UseTestnet": false`: Routes orders to Binance Mainnet. Real orders additionally require `EnableLiveOrders` and `LiveTradingAcknowledged` to be explicitly enabled. **This can trade real money.**

Keep `EnableLiveOrders` disabled unless you have deliberately reviewed the configuration and tested the bot in Paper mode and on Testnet. Never commit API keys, API secrets, or password hashes.

## 🗺️ The Roadmap: What's in Store for V2?

V2 is focused on transforming the bot from a monolithic system into an **Agentic Trading Platform** powered by AI.

### 1. The AI Agent Architecture (The "Brain")
We will replace the hardcoded rule-based logic with a multi-agent system:
* **The Analyst Agent**: Uses an LLM (like Gemini Flash or Llama 3) to read full news articles, parse sentiment nuance, and assign a volatility-weighted confidence score to assets.
* **The Strategy Agent**: Receives Technical Analysis (TA) from the bot and Fundamental Analysis (FA) from the Analyst Agent, then makes a reasoned trade decision (e.g., "RSI says buy, but the SEC just sued Binance; I will veto").
* **The Executor Agent**: Optimizes order execution by splitting large trades into limit orders to minimize slippage.
* **The Risk Agent**: Constantly monitors portfolio correlation and macro-market conditions, capable of triggering the Kill Switch autonomously.

### 2. Exchange-Side Trailing Stops
Currently, the bot tracks trailing stops locally. In V2, the bot will dynamically Cancel and Replace (Cancel-Replace) the actual OCO orders on Binance as the price moves, ensuring the exchange protects the profits even if the bot goes offline.

### 3. Telegram Alerts & Remote Control
* Real-time Telegram notifications for trade executions, Daily Loss limits hit, and pending-order recovery.
* An interactive Telegram bot to type `/arm`, `/disarm`, or `/status` remotely.

### 4. Advanced Backtesting (Walk-Forward & Monte Carlo)
* Implement Walk-Forward Analysis to prevent overfitting.
* Run Monte Carlo simulations to test how the strategy handles randomized historical price paths.

### 5. Dockerization & Cloud Deployment
* Provide a `Dockerfile` and `docker-compose.yml` for one-click deployment to a $5/month DigitalOcean droplet or AWS EC2 instance.
* Migrate from SQLite to PostgreSQL for high-availability setups.

---
*Built with passion, deep-seeking, and a lot of coffee. We ball.* 🏀🚀
