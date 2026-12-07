# 🚀 CryptoForge v1.0.0 Release Notes

**Release Date:** December 7, 2026
**Status:** Production Ready (Testnet Validated)
**Repository:** [CryptoForge](https://github.com/Nosenga/CryptoForge)

## 📖 Overview
CryptoForge is the dedicated C#/.NET 8 execution engine powering the Spot Crypto division of the TradeForge ecosystem. This v1.0.0 release marks the completion of a rigorous security, logic, and architecture audit. The platform is fully capable of autonomous multi-timeframe trading, dynamic regime switching, and exchange-side OCO protection.

---

## 🛡️ Audit & Hardening Status: COMPLETE
All findings from the multi-agent security and logic audits (Items 1–5, P3, P4, P5, Startup Gate) have been successfully addressed and approved. 

**Key Fixes Implemented in v1.0.0:**
*   **Concurrency & Data Integrity:** Locked trade paths with `SemaphoreSlim`, implemented `RowVersion` tokens on the Portfolio, and added exponential backoff for rate limits.
*   **Execution Safety:** Fixed the "ghost order" race condition. Orders now save as `Pending` *before* hitting the exchange.
*   **OCO Protection:** Upgraded the database to store `OcoListId` in a dedicated column. The bot now safely aborts a close order if the OCO cancellation fails, preventing naked short positions.
*   **Multi-Timeframe Engine:** Separated the 1H Macro Trend (SMA50/ADX) from the 15m execution logic to prevent choppy market losses.
*   **Micro-Target Math:** The scalper now calculates a net-correct profit target using `(1 + fee) * (1 + target) / (1 - fee)` to ensure real profit after Binance fees.
*   **Fail-Closed Startup Gate:** The bot will refuse to start if the `ReconciliationGate` cannot verify open positions on the exchange.

---

## 🧪 Test Coverage
*   **160 Automated Tests Passing**
*   Coverage includes: concurrency, DB migrations, fee math, regime flips, OCO safety, multi-timeframe logic, signal expiry, and dashboard reasoning.

---

## ⚠️ Runbook & Safety Warnings
**Operators must read this before running in Live Mode.**

1.  **Imported Positions:** If the bot restarts and imports an orphaned position from the exchange, it has **no exchange-side protection** (no OCO) until manually verified. Look for the yellow `[!] Verify Import` button on the Trading page. Entering the correct entry price clears the warning and allows the bot to place an OCO.
2.  **Testnet Environment:** Binance Testnet is for testing API behavior (OCOs, rate limits, fills) only. Testnet prices are synthetic and **must not** be used to evaluate strategy profitability.
3.  **Live Trading Gate:** Real money trading requires `Mode: Live`, `UseTestnet: false`, `EnableLiveOrders: true`, AND the `LiveTradingAcknowledged` flag to be set securely via **user-secrets or environment variables**. Setting this in `appsettings.json` will not bypass the gate.

---

## 🗺️ The Roadmap: What's in Store for V2?
The infrastructure is now stable, secure, and fast. V2 will focus on transforming CryptoForge from a rule-based system into an **Agentic Trading Platform**.

*   **The AI Agent Architecture:** Integrating LLMs (Gemini Flash/Llama 3) to read full news articles and assign volatility-weighted sentiment scores.
*   **Exchange-Side Trailing Stops:** Dynamically cancelling and replacing OCOs on Binance as the price moves.
*   **Telegram Alerts & Remote Control:** Real-time notifications and `/arm`, `/disarm`, `/status` commands.
*   **Walk-Forward Backtesting:** Advanced historical testing to prevent overfitting.
*   **Dockerization & Cloud Deployment:** One-click deployment to a $5/month DigitalOcean droplet.

---
*Built with passion, deep-seeking, and a lot of coffee. We ball.* 🏀🚀