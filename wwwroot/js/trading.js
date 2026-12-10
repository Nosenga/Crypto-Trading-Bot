// Trading page: live current price + position sizer.
// Price comes from GET /Trading/GetPrice?symbol=..., refreshed every 5 s
// and whenever the symbol changes.
(() => {
  const page = document.getElementById('tradingPage');
  const symbolSelect = document.getElementById('Symbol');
  const priceInput = document.getElementById('currentPrice');
  const riskInput = document.getElementById('riskPercent');
  const slInput = document.getElementById('slPercent');
  const sizeOut = document.getElementById('positionSize');
  const qtyOut = document.getElementById('positionQty');
  if (!page || !priceInput) return;

  const balance = Number(page.dataset.balance) || 0;
  let currentPrice = 0;
  let requestId = 0;

  const usd = value => '$' + value.toLocaleString(undefined, {
    minimumFractionDigits: 2, maximumFractionDigits: 2
  });

  async function refreshPrice() {
    const symbol = symbolSelect ? symbolSelect.value : '';
    if (!symbol) return;
    const id = ++requestId;
    try {
      const response = await fetch(
        '/Trading/GetPrice?symbol=' + encodeURIComponent(symbol),
        { headers: { Accept: 'application/json' }, credentials: 'same-origin' });
      if (!response.ok) throw new Error('HTTP ' + response.status);
      const price = Number(await response.json());
      if (id !== requestId) return; // a newer request (symbol change) won
      if (Number.isFinite(price) && price > 0) {
        currentPrice = price;
        priceInput.value = price.toLocaleString(undefined, {
          minimumFractionDigits: 2, maximumFractionDigits: 8 });
      } else {
        currentPrice = 0;
        priceInput.value = 'Unavailable';
      }
    } catch (error) {
      if (id !== requestId) return;
      console.warn('[Trading] Price fetch failed:', error);
      currentPrice = 0;
      priceInput.value = 'Unavailable';
    }
    updateSizer();
  }

  // Risk amount = balance × risk %.
  // Position value = risk amount / stop-loss distance (as a fraction),
  // so hitting the stop loses exactly the risk amount.
  // Quantity = position value / price
  //          = risk amount / stop-loss distance in price units.
  function updateSizer() {
    if (!sizeOut) return;
    const riskPct = Number(riskInput && riskInput.value);
    const slPct = Number(slInput && slInput.value);
    if (!(balance > 0) || !(riskPct > 0) || !(slPct > 0)) {
      sizeOut.textContent = usd(0);
      if (qtyOut) qtyOut.textContent = 'Enter risk and stop distance above 0';
      return;
    }
    const riskAmount = balance * riskPct / 100;
    const positionValue = riskAmount / (slPct / 100);
    sizeOut.textContent = usd(positionValue);
    if (qtyOut) {
      if (currentPrice > 0) {
        const stopDistance = currentPrice * slPct / 100;
        const quantity = riskAmount / stopDistance;
        qtyOut.textContent = quantity.toFixed(8).replace(/\.?0+$/, '') +
          ' units at current price, risking ' + usd(riskAmount);
      } else {
        qtyOut.textContent = 'Risking ' + usd(riskAmount) + ' (waiting for price)';
      }
    }
  }

  if (symbolSelect) symbolSelect.addEventListener('change', refreshPrice);
  [riskInput, slInput].forEach(input => {
    if (input) input.addEventListener('input', updateSizer);
  });

  updateSizer();
  refreshPrice();
  setInterval(() => {
    if (!document.hidden) refreshPrice();
  }, 5000);
})();
