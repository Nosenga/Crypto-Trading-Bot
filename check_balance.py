import hmac
import hashlib
import time
import requests

API_KEY = "4HWQCWXnwQirEd55I3nSPSsZmtQOUk5Axzm7NA4JYsr9V3jdcKY0wpdIeS79mNGl"
API_SECRET = "EdZW6Va4Hr4hKHRJyi4EAmFQRsXuper6ZY0JB51HVY8eFjuP0xNgYb2tOYQUccM4"

url = "https://testnet.binance.vision/api/v3/account"
params = {
    "timestamp": int(time.time() * 1000)
}

# 1. Build query string from params
query_string = "&".join([f"{k}={v}" for k, v in params.items()])

# 2. Sign it
signature = hmac.new(
    API_SECRET.encode('utf-8'),
    query_string.encode('utf-8'),
    hashlib.sha256
).hexdigest()

# 3. ADD the signature to params (this was the bug)
params["signature"] = signature

headers = {"X-MBX-APIKEY": API_KEY}

response = requests.get(url, headers=headers, params=params)

if response.status_code == 200:
    data = response.json()
    print("=== BALANCES ===")
    found = False
    for balance in data['balances']:
        free = float(balance['free'])
        if free > 0:
            print(f"{balance['asset']}: {free}")
            found = True
    if not found:
        print("(empty — no assets)")
else:
    print(f"Error {response.status_code}: {response.text}")