# GameCore Services

**English** · [Tiếng Việt](README.vi.md)

Consent, ads, in-app purchases, remote config, analytics and crash reporting for games built on [GameCoreFramework](https://github.com/O-S-K/GameCoreFramework).
Game code talks to one set of interfaces; each SDK sits behind a small adapter, so changing the ads network does not touch the game.

> **Status: 0.1.0.** Adapters: Google UMP, AdMob, AppLovin MAX, Unity IAP 5, Firebase (Analytics, Crashlytics, Remote Config), AppsFlyer, Facebook, TikTok.
> Not yet run on a real device.
> In the Editor and in development builds, every SDK that is missing is simulated; in a release build it is simply off.

## Requirements
- Unity 2022.3+ (tested on Unity 6000.3)
- `com.gamecore.framework` 0.9.0 and UniTask

## Setup
1. Create the settings: **Create > GameCore > Services > Game Services Settings** (also on the Hub page *Packages › Services*).
2. Add **GameCore > Game Services Installer** next to your `AppBootstrapper` and assign the settings.
3. Create an asset for each SDK you use (**Create > GameCore > Services > ...**) and add it to **Adapters** in the settings. See [SDK adapters](#sdk-adapters).
4. Start the services on the loading screen:

```csharp
protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
{
    // Load the player's save first, then say how purchased items are given.
    Core.Get<IIapService>().SetDelivery(GiveItemAsync);

    var pipeline = new AsyncBootPipeline(Core.Events, Core.Log);
    Core.Get<GameServicesBoot>().AddTo(pipeline);
    await pipeline.RunAsync(ct: ct);
}
```

Startup order: **consent → remote config + analytics + crash reports → ads and store in the background**. Only the consent form can
hold the loading screen; every SDK has a time limit.

## Ads

```csharp
var ads = Core.Get<IAdsService>();
ads.PlayerLevel = level;

reviveButton.interactable = ads.CanShow(AdFormat.Rewarded, "revive_player");
AdResult result = await ads.ShowRewardedAsync("revive_player");
if (result.Rewarded) Revive();

await ads.ShowInterstitialAsync("level_end"); // returns at once when a rule blocks it; see result.BlockReason
```

- **App open:** on the loading screen, `if (await ads.WaitUntilReadyAsync(AdFormat.AppOpen, "app_start", 4f)) await ads.ShowAppOpenAsync("app_start");`.
  Turn on *App Open On Resume* to show one when the player comes back. It is skipped after an ad, a purchase window or the consent form;
  set `HoldAppOpenOnResume` while your game opens a share sheet or a browser.
- **Banner, MREC, native:** `ads.ShowView(AdFormat.Native, "shop", AdViewLayout.Over(slot))` and `ads.HideView(AdFormat.Native)`. They keep
  retrying until hidden. The SDK draws them above all Unity UI, so hide them while a popup is open.
- A format with an empty ad unit id is off.
- Every call needs a placement id. Placements can have their own cooldown and session limit in the settings.
- Interstitials respect an interval (rewarded ads count too), a start level and a delay at the beginning of the session.
- Failed loads are retried after 2s, 4s, 8s... up to 64s.
- Time and audio stop while an ad is open and return to their previous state, so an open pause menu stays paused.

## In-app purchases

```csharp
async UniTask<bool> GiveItemAsync(IapPurchase purchase, CancellationToken ct)
{
    if (save.Transactions.Contains(purchase.TransactionId)) return true; // already given
    if (purchase.Product.Id == "gems_100") save.Gems += 100;
    save.Transactions.Add(purchase.TransactionId);
    return await Core.Storage.SaveAsync("profile", save, ct: ct);          // true only when it is on disk
}

IapResult result = await Core.Get<IIapService>().PurchaseAsync("gems_100");
```

- The store is told about the delivery only after your callback returned true. After a crash, the purchase comes back at the next launch.
- **Keep the transaction id in the same save as the item**, as above. It closes the last gap: the app being killed right after your save.
- Register an `IReceiptValidator` to check receipts. Prefer your server; a check on the device only stops simple cracks.
- Products marked *Removes Ads* turn off interstitials and banners. Rewarded ads stay.
- Subscriptions: purchases are delivered, but whether one is still active must come from the store or your server.

## Remote config

```csharp
float speed = Core.Get<IRemoteConfigService>().GetFloat("enemy_speed", 3.5f);
```

Lookup order: fetched → cached from the last session → defaults in the settings → the fallback in the call. An answer that arrives
after the time limit is used at the next launch, so values never change in the middle of a game.

Keys read by the ads service: `ads_enabled`, `interstitial_interval`, `interstitial_start_level`, `interstitial_first_delay`,
`app_open_on_resume`, `app_open_interval`, `ad_<placement>_enabled`.

## Analytics and crash reports

```csharp
var analytics = Core.Get<IAnalyticsService>();
analytics.LevelStart(5);
analytics.LevelFail(5, seconds: 42f, reason: "no_hp");
analytics.CurrencySpent("gold", 200, sink: "upgrade_gun", balance: save.Gold);

Core.Get<ICrashService>().SetKey("level", "5");
```

- Events sent before the SDKs are ready are queued. Without consent they are dropped.
- Each provider declares what it wants (`Events`, `AdRevenue`, `Purchases`). Leave out what an SDK already reports by itself, or revenue is counted twice.
- Warnings and errors from the GameCore log are added to crash reports as context.

## SDK adapters
Install the SDK as its own documentation describes. The package finds it and compiles only the matching adapter.

| Adapter | Tested with | Notes |
|---|---|---|
| Google Consent (UMP) | Google Mobile Ads 11.2.0 | Reads each choice (analytics, ad data, personalization), not only "may request ads" |
| AdMob | Google Mobile Ads 11.2.0 | Interstitial, rewarded, app open, banner, MREC, native. The Editor shows only a preview box for native. Development builds use Google's test ads; a loaded ad is replaced before it expires |
| AppLovin MAX | 9.7.1 | Interstitial, rewarded, app open, banner, MREC. Switch off MAX's own privacy flow in the Integration Manager, or the player sees two forms. UMP needs the Google Mobile Ads plugin. The Editor does not draw MREC |
| Unity IAP | 5.2.1 (needs 5.0+) | Products come from the Game Services settings |
| Firebase Analytics | 13.11.0 | Ad revenue is off by default: AdMob linked to Firebase already shares it |
| Firebase Crashlytics | 13.11.0 | |
| Firebase Remote Config | 13.11.0 | |
| AppsFlyer | 6.18.1 | Turn purchases off when you use the Purchase Connector |
| Facebook | 19.0.1 | Ad revenue and purchases are off by default: Meta can log both by itself |
| TikTok | 1.7.2 | Import the **TikTok Adapter** sample after the SDK. No ad revenue: TikTok documents its format only to partners. In the Editor events are only logged |
| iOS Tracking Prompt | not built for iOS yet | No extra SDK. Write the message shown in the prompt; the build adds it to Info.plist |

- Firebase and Facebook normally collect from the first second. Builds that contain their adapter have collection switched off until the player agreed.
- Use one `IAdsProvider`: AdMob or MAX, not both. With MAX, set *Mediation* to `ApplovinMax` in the AppsFlyer adapter and turn on ad revenue in the Firebase adapter.
- **Remove an SDK while Unity is open.** If it was deleted while Unity was closed, the project shows compile errors: remove the matching
  `GAMECORE_SDK_...` from **Player Settings > Scripting Define Symbols** for each platform.
- When a store or an SDK changes its rules, only its file under `Adapters/` changes. Check the consent setup with whoever is responsible for privacy before each release.

### Writing your own
Implement the interface, then register it from a `ServicesAdapter` asset or directly in the container; order does not matter.

| SDK | Interface |
|---|---|
| Consent | `IConsentProvider` (and `ITrackingPermissionProvider` for the iOS prompt) |
| Ads or mediation | `IAdsProvider` |
| Store | `IIapProvider` |
| Remote config | `IRemoteConfigProvider` |
| Analytics or attribution | `IAnalyticsProvider`, with `container.RegisterCollectionItem<IAnalyticsProvider>(...)` |
| Crash reports | `ICrashProvider` |

Callbacks may arrive on any thread: the services return to the main thread before calling game code.

A release build without an `IConsentProvider` keeps ads and analytics off. If your game collects consent in another way, register
`AlwaysAllowedConsentProvider` yourself.

## Trying failure cases
In the Editor, set `SimulatedServices.AdsFailToLoad`, `PlayerClosesRewardedEarly` or `PurchaseOutcome`, or import the **Services Playground** sample.

## License
[MIT](LICENSE.md)
