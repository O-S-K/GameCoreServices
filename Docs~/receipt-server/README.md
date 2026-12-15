# Receipt server

A Cloudflare Worker that asks Google Play or the App Store whether a purchase is real. One file, no dependencies.

> **Not tested against the live stores.** The logic was only run with simulated store answers. Before release, try a real test
> purchase, a refunded one and a made-up transaction id on each store.

## Contract

The game sends `POST` with JSON:

```json
{
  "platform": "google",
  "appId": "com.example.game",
  "productId": "gems_small",
  "storeProductId": "com.example.gems_small",
  "productType": "Consumable",
  "transactionId": "...",
  "receipt": "..."
}
```

| Answer | Meaning in the game |
|---|---|
| `200 {"valid":true}` | The item is delivered. |
| `200 {"valid":false}` | Nothing is delivered and the purchase is not confirmed. |
| anything else, or no answer | Unknown. The game asks again later. |

Any server that follows this contract works; this one is only an example.

## Setup

1. Copy this folder into a private repository and set `GOOGLE_PACKAGE_NAME` and `APPLE_BUNDLE_ID` in `wrangler.toml`.
2. Google Play:
   1. In Google Cloud, enable the **Google Play Android Developer API** and create a service account with a JSON key.
   2. In the Play Console, under **Users and permissions**, invite the service account's email and allow it to view financial
      data and to manage orders and subscriptions for the game. New permissions can take a day to work.
   3. `npx wrangler secret put GOOGLE_SERVICE_ACCOUNT` and paste the whole JSON file.
3. App Store:
   1. In App Store Connect, under **Users and Access > Integrations > In-App Purchase**, create a key and download the `.p8` file.
   2. Set `APPLE_ISSUER_ID`, `APPLE_KEY_ID` and `APPLE_PRIVATE_KEY` (the file's content) with `npx wrangler secret put`.
4. `npx wrangler deploy`
5. In Unity, create **GameCore > Services > Receipt Server**, enter the `https://` address and add it to the adapters of the
   Game Services settings.

For only one store, leave the other store's id empty. Never commit the JSON key or the `.p8` file.

## Good to know

- It is stateless: it says whether a purchase is real, not whether another player already used it. With player accounts, also
  store each transaction id together with its player and refuse it for anyone else.
- The address is public. Add a Cloudflare rate limiting rule.
- `APPLE_ALLOW_SANDBOX` must stay `"true"` during App Review, because reviewers buy in the sandbox.
- A wrong key or missing permission answers with an error, so purchases wait instead of being refused. Watch `npx wrangler tail`
  after each change.
