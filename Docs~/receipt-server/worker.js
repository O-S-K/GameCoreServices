// Receipt check for GameCore Services, as a Cloudflare Worker. See README.md.
//
// 200 {"valid":true|false} is a decision. Every other status means "could not decide" and the game asks again later, so
// anything that is not clearly a refusal by the store must end in an error status, never in valid:false.

const MAX_BODY = 200_000;
const APPLE_PRODUCTION = "https://api.storekit.itunes.apple.com";
const APPLE_SANDBOX = "https://api.storekit-sandbox.itunes.apple.com";

class HttpError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

export default {
  async fetch(request, env) {
    try {
      if (request.method !== "POST") throw new HttpError(405, "POST only");
      const text = await request.text();
      if (text.length > MAX_BODY) throw new HttpError(413, "too large");
      return reply(200, { valid: await check(parse(text), env) });
    } catch (error) {
      const known = error instanceof HttpError;
      console.error(known ? error.message : error.stack || String(error));
      return reply(known ? error.status : 500, { error: known ? error.message : "internal error" });
    }
  },
};

function reply(status, body) {
  return new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store" } });
}

function parse(text) {
  let body;
  try {
    body = JSON.parse(text);
  } catch {
    throw new HttpError(400, "bad JSON");
  }
  for (const key of ["platform", "appId", "storeProductId", "productType", "transactionId"])
    if (!body || typeof body[key] !== "string" || body[key] === "") throw new HttpError(400, `missing ${key}`);
  return body;
}

async function check(purchase, env) {
  if (purchase.platform === "google") {
    if (!env.GOOGLE_PACKAGE_NAME || purchase.appId !== env.GOOGLE_PACKAGE_NAME) throw new HttpError(400, "unknown app");
    return checkGoogle(purchase, env);
  }
  if (purchase.platform === "apple") {
    if (!env.APPLE_BUNDLE_ID || purchase.appId !== env.APPLE_BUNDLE_ID) throw new HttpError(400, "unknown app");
    return checkApple(purchase, env);
  }
  throw new HttpError(400, "unknown platform");
}

// ------------------------------------------------------------------------------------------------------------ Google Play

// Unity IAP's transaction id on Google Play is the purchase token.
async function checkGoogle(purchase, env) {
  const isSubscription = purchase.productType === "Subscription";
  const token = encodeURIComponent(purchase.transactionId);
  const base = `https://androidpublisher.googleapis.com/androidpublisher/v3/applications/${encodeURIComponent(env.GOOGLE_PACKAGE_NAME)}/purchases`;
  const url = isSubscription
    ? `${base}/subscriptionsv2/tokens/${token}`
    : `${base}/products/${encodeURIComponent(purchase.storeProductId)}/tokens/${token}`;

  const response = await fetch(url, { headers: { authorization: `Bearer ${await googleAccessToken(env)}` } });
  const body = await readJson(response);
  if (!response.ok) {
    const reason = body?.error?.errors?.[0]?.reason;
    // A wrong package name or missing permission also answers 4xx, so only these clear cases refuse the purchase.
    if (response.status === 410) return false;
    if (response.status === 404 && reason === "purchaseTokenNotFound") return false;
    if (response.status === 400 && reason === "invalid") return false;
    throw new HttpError(502, `Google Play answered ${response.status} ${reason ?? ""}`);
  }
  if (!body) throw new HttpError(502, "Google Play answered without JSON");

  if (!isSubscription) {
    if (body.purchaseState === 2) throw new HttpError(503, "payment pending");
    return (body.purchaseState ?? 0) === 0;
  }

  if (body.subscriptionState === "SUBSCRIPTION_STATE_PENDING") throw new HttpError(503, "payment pending");
  const running = ["SUBSCRIPTION_STATE_ACTIVE", "SUBSCRIPTION_STATE_IN_GRACE_PERIOD", "SUBSCRIPTION_STATE_CANCELED"];
  return running.includes(body.subscriptionState)
    && (body.lineItems ?? []).some((i) => i.productId === purchase.storeProductId && Date.parse(i.expiryTime) > Date.now());
}

let googleToken = null; // reused while this worker instance lives

async function googleAccessToken(env) {
  const now = Math.floor(Date.now() / 1000);
  if (googleToken && googleToken.expires > now + 60) return googleToken.value;

  if (!env.GOOGLE_SERVICE_ACCOUNT) throw new HttpError(500, "GOOGLE_SERVICE_ACCOUNT is not set");
  const account = JSON.parse(env.GOOGLE_SERVICE_ACCOUNT);
  const assertion = await signJwt(
    { alg: "RS256", typ: "JWT", kid: account.private_key_id },
    {
      iss: account.client_email,
      scope: "https://www.googleapis.com/auth/androidpublisher",
      aud: "https://oauth2.googleapis.com/token",
      iat: now,
      exp: now + 3600,
    },
    account.private_key,
    { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" },
    "RSASSA-PKCS1-v1_5",
  );
  const response = await fetch("https://oauth2.googleapis.com/token", {
    method: "POST",
    headers: { "content-type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({ grant_type: "urn:ietf:params:oauth:grant-type:jwt-bearer", assertion }),
  });
  const body = await readJson(response);
  if (!response.ok || !body?.access_token) throw new HttpError(502, `Google sign-in failed: ${response.status}`);
  googleToken = { value: body.access_token, expires: now + (body.expires_in ?? 3600) };
  return googleToken.value;
}

// -------------------------------------------------------------------------------------------------------------- App Store

async function checkApple(purchase, env) {
  if (!/^\d{1,32}$/.test(purchase.transactionId)) return false;

  let info = await appleTransaction(APPLE_PRODUCTION, purchase.transactionId, env);
  // TestFlight and App Review buy in the sandbox with the release build.
  if (!info && env.APPLE_ALLOW_SANDBOX !== "false") info = await appleTransaction(APPLE_SANDBOX, purchase.transactionId, env);
  if (!info) return false;

  return info.bundleId === env.APPLE_BUNDLE_ID
    && info.productId === purchase.storeProductId
    && !info.revocationDate
    && (!info.expiresDate || info.expiresDate > Date.now());
}

/** Null when Apple does not know the transaction. */
async function appleTransaction(host, transactionId, env) {
  const response = await fetch(`${host}/inApps/v1/transactions/${transactionId}`, { headers: { authorization: `Bearer ${await appleJwt(env)}` } });
  const body = await readJson(response);
  if (response.ok) {
    if (!body?.signedTransactionInfo) throw new HttpError(502, "App Store answered without a transaction");
    // Fetched from Apple over TLS, so the signature does not have to be checked again.
    return JSON.parse(new TextDecoder().decode(fromBase64(body.signedTransactionInfo.split(".")[1])));
  }
  if (body?.errorCode === 4040010 || body?.errorCode === 4000006) return null; // transaction not found, invalid transaction id
  throw new HttpError(502, `App Store answered ${response.status} ${body?.errorCode ?? ""}`);
}

async function appleJwt(env) {
  for (const key of ["APPLE_ISSUER_ID", "APPLE_KEY_ID", "APPLE_PRIVATE_KEY"]) if (!env[key]) throw new HttpError(500, `${key} is not set`);
  const now = Math.floor(Date.now() / 1000);
  return signJwt(
    { alg: "ES256", typ: "JWT", kid: env.APPLE_KEY_ID },
    { iss: env.APPLE_ISSUER_ID, iat: now, exp: now + 600, aud: "appstoreconnect-v1", bid: env.APPLE_BUNDLE_ID },
    env.APPLE_PRIVATE_KEY,
    { name: "ECDSA", namedCurve: "P-256" },
    { name: "ECDSA", hash: "SHA-256" },
  );
}

// ----------------------------------------------------------------------------------------------------------------- shared

async function readJson(response) {
  try {
    return await response.json();
  } catch {
    return null;
  }
}

async function signJwt(header, claims, pem, keyAlgorithm, signAlgorithm) {
  const der = fromBase64(pem.replace(/-----[^-]+-----/g, "").replace(/\\n|\s/g, ""));
  const key = await crypto.subtle.importKey("pkcs8", der, keyAlgorithm, false, ["sign"]);
  const utf8 = new TextEncoder();
  const data = `${toBase64Url(utf8.encode(JSON.stringify(header)))}.${toBase64Url(utf8.encode(JSON.stringify(claims)))}`;
  const signature = await crypto.subtle.sign(signAlgorithm, key, utf8.encode(data));
  return `${data}.${toBase64Url(new Uint8Array(signature))}`;
}

function fromBase64(text) {
  return Uint8Array.from(atob(text.replace(/-/g, "+").replace(/_/g, "/")), (c) => c.charCodeAt(0));
}

function toBase64Url(bytes) {
  let text = "";
  for (const b of bytes) text += String.fromCharCode(b);
  return btoa(text).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}
