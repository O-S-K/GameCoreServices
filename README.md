# GameCore Services

**English** · [Tiếng Việt](README.vi.md)

Consent, ads, in-app purchases, offers, remote config, analytics, crash reporting and live operations for games built on [GameCoreFramework](https://github.com/O-S-K/GameCoreFramework).
Game code talks to one set of interfaces; each SDK sits behind a small adapter, so changing the ads network does not touch the game.

> **Status: 0.3.0.** Adapters: Google UMP, AdMob, AppLovin MAX, Unity IAP 5, Firebase (Analytics, Crashlytics, Remote Config), AppsFlyer, Facebook, TikTok, Google Play Review, Unity Mobile Notifications.
> **Tried on one Android phone** (IL2CPP, arm64): AdMob with Google's test ads, Firebase Analytics and Remote Config; Crashlytics starts and records errors.
> **Not tried on a device:** the European consent form, real purchases, MAX, AppsFlyer, Facebook, TikTok, the rating dialog and notifications. Nothing has been built for iOS.
> In the Editor and in development builds, every SDK that is missing is simulated; in a release build it is simply off.

## Requirements
- Unity 2022.3+ (tested on Unity 6000.3)
- `com.gamecore.framework` 0.9.0 and UniTask

## Setup
1. Open **GameCore > Services > Control Panel** and click **Create settings and use the installed SDKs**. It also adds an adapter for each SDK it finds.
2. Fill in the keys. The **Setup** page lists what is still missing and opens the right asset. See [SDK adapters](#sdk-adapters).
3. Add **GameCore > Game Services Installer** next to your `AppBootstrapper` and assign the settings.
4. Start the services on the loading screen:

```csharp
protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
{
    // Load the player's save first, then say how purchased items are given.
    Core.Get<IIapService>().OnGiveItem(GiveItemAsync);

    var pipeline = new AsyncBootPipeline(Core.Events, Core.Log);
    Core.Get<GameServicesBoot>().AddTo(pipeline);
    await pipeline.RunAsync(ct: ct);
}
```

Startup order: **consent → remote config + analytics + crash reports → ads and store in the background**. Only the consent form can
hold the loading screen; every SDK has a time limit.

## Control Panel
Also the **Services** page of the GameCore Hub.

| Page | For |
|---|---|
| Setup | Installed SDKs, missing keys and other mistakes |
| Placements, Products, Offers, Experiments | Tables with search, details and the code to copy |
| Remote Config | Default values, and overrides while playing |
| Rules | Ad pacing, ad breaks, revenue events, rating prompt, updates, notifications, connection |
| Live | In Play Mode: why each ad is blocked, test buttons and the event log |

A release build stops when the settings contain an error, such as a missing ad unit id. Development builds only log it.
On a device, add **GameCore > Services Debug Panel** to a scene: it shows the same information in development builds and removes itself in release builds.

## Ads

```csharp
var ads = Core.Get<IAdsService>();
ads.PlayerLevel = level;

reviveButton.interactable = ads.CanShow(AdFormat.Rewarded, "revive_player");
ads.ShowRewarded("revive_player", status =>
{
    if (status == AdStatus.Rewarded) Revive();
    else if (status == AdStatus.NotReady) ShowToast("No ad yet, try again later");
});

ads.ShowInterstitial("level_end", _ => LoadNextLevel()); // go on whatever the status is
```

| `AdStatus` | Meaning |
|---|---|
| `Rewarded` | Watched to the end: give the reward |
| `Closed` | Shown and closed, without a reward |
| `NotReady` | Not loaded yet or blocked by a rule; `ads.GetBlockReason` tells which |
| `Failed` | The ad did not open |

- The callback runs exactly once on the main thread. Lines after the call do not wait for it. If the object may be destroyed meanwhile, start with `if (this == null) return;`.
- Every callback method also has an `Async` version for `await`, with the full result, e.g. `ShowRewardedAsync`.

- **App open:** on the loading screen, `ads.ShowAppOpen("app_start", 4f, _ => EnterGame());`.
  Turn on *App Open On Resume* to show one when the player comes back. It is skipped after an ad, a purchase window or the consent form;
  set `HoldAppOpenOnResume` while your game opens a share sheet or a browser.
- **Banner, MREC, native:** `ads.ShowView(AdFormat.Native, "shop", AdViewLayout.Over(slot))` and `ads.HideView(AdFormat.Native)`. They keep
  retrying until hidden. The SDK draws them above all Unity UI, so hide them while a popup is open.
- A format with an empty ad unit id is off.
- Every call needs a placement id. Placements can have their own cooldown and session limit in the settings.
- Interstitials respect an interval (rewarded ads count too), a start level and a delay at the beginning of the session.
- **Pacing by level:** rules such as "from level 3: every 90 s and every 2nd level; from level 10: every 60 s". Call `ads.LevelFinished()` after each level.
  Remote config can replace them with one line: `ad_schedule` = `3:90:2;10:60:1` (from level : seconds : every n levels).
- **Ad breaks:** for long levels, `Core.Get<IAdBreakService>().Start()` shows an interstitial every few minutes of play, always after a countdown.
  Set `Hold` during a boss fight. **Ad Break Countdown** shows the countdown on a label.
- **Popups and banners:** the component **Hide Ads While Open** on a popup hides banners and native ads while it is open, and shows the same ads again afterwards.
  In code: `using (ads.HideViewsWhile()) { ... }`. **Banner Area** makes room for the banner and can be its background; `ads.GetViewHeight(AdFormat.Banner)` is its height in pixels.
- **Weak phones:** at 2200 MB of memory or less, full-screen ads are loaded one after the other. You can also switch formats off there. `ad_weak_device_ram` changes the limit remotely.
- **Price floors (AdMob):** extra ad units with a high floor are tried first, then the normal one. MAX does this by itself.
- **Ad Slot** is a component that keeps a native ad or rectangle over a UI element. `FullScreenNativeAd.ShowAsync("placement")` fills the screen with a native ad and a close button.
- *Reward With Interstitial* gives the reward for an interstitial when no rewarded ad is ready. It is **off by default: AdMob and other networks forbid it** and can suspend the account.
- Failed loads are retried after 2s, 4s, 8s... up to 64s.
- Time and audio stop while an ad is open and return to their previous state, so an open pause menu stays paused.

### Experiments
An experiment splits the players into groups with different remote config values. A player keeps the group, and analytics receives it as the
user property `exp_<id>`. `exp_<id>_enabled` = `false` stops it remotely.

### Revenue events
`IRevenueTracker` adds up the ad revenue of each player. It sends one event for each collected 0.01 USD and one for each milestone you define, so that campaigns
can look for players with that value. Only revenue reported in USD is counted.

## In-app purchases

```csharp
async UniTask<bool> GiveItemAsync(IapPurchase purchase)
{
    if (save.Transactions.Contains(purchase.TransactionId)) return true; // already given
    if (purchase.Product.Id == "gems_100") save.Gems += 100;
    save.Transactions.Add(purchase.TransactionId);
    return await Core.Storage.SaveAsync("profile", save);   // true only when it is on disk
}

Core.Get<IIapService>().Purchase("gems_100", status =>            // for messages only
{
    if (status == BuyStatus.Success) RefreshGems();
    else if (status == BuyStatus.Pending) ShowToast("In progress, you get it later");
    else if (status == BuyStatus.NotReady) ShowToast("No connection to the store");
    else if (status == BuyStatus.Failed) ShowToast("Purchase failed");
});
```

`BuyStatus`: `Success`, `Pending` (given later through `OnGiveItem`), `Cancelled`, `NotReady` (the store cannot be reached), `Failed`.

- The store is told about the delivery only after your callback returned true. After a crash, the purchase comes back at the next launch.
- **Keep the transaction id in the same save as the item**, as above. It closes the last gap: the app being killed right after your save.
- **Receipt check:** add the *Receipt Server* adapter with the address of your server. A sample Cloudflare Worker for Google Play and the App Store is in
  [Docs~/receipt-server](Docs~/receipt-server/README.md); it has not been tested against the live stores. Without an answer, the purchase waits and is checked again later.
- Products marked *Removes Ads* turn off interstitials and banners while they are owned or subscribed to. Rewarded ads stay.
- **Refunds:** a permanent product such as `no_ads` is taken back when the store has not listed it at three launches in a row, because Google Play errors can look like an empty list. `OwnershipChanged` is raised; unlock such items with `IsOwned`, not only with your own save.
- When the store never answers, `Purchase` reports `Pending` after two minutes and the player can buy again. A late purchase is still given.

### Subscriptions
```csharp
if (iap.TryGetSubscription("vip", out IapSubscription vip)) Show(vip.ExpiresAtUtc, vip.IsFreeTrial, vip.IsCancelled);
iap.SubscriptionChanged += id => RefreshVip(iap.IsSubscribed(id));
```
Give the benefit while `IsSubscribed` is true, not in the delivery callback. When the store cannot be reached or does not list it, a subscription stays active until its end plus one day. It ends earlier when it is missing at three launches in a row, e.g. after a refund.
On Google Play the end date is estimated on the device; use the receipt server when it must be exact.

### Timed offers
```csharp
var offers = Core.Get<IOfferService>();
if (offers.TryGetPrices("starter", out OfferPrices p))
    Show(p.Price.PriceText, p.HasDiscount ? p.Original.PriceText : "", p.DiscountPercent, offers.GetTimeLeft("starter"));
offers.Buy("starter", status => { if (status == BuyStatus.Success) CloseOffer(); });
```
Offers start at a level or with `TryStart`, end by themselves and come back after a cooldown. The crossed-out price is the price of another product that is
really sold in the store, so the discount is never made up. Moving the device clock back does not extend an offer.

## Live operations

```csharp
Core.Get<IReviewService>().Rate("level_10_won");                        // asks only when the rules allow it

var update = Core.Get<IAppUpdateService>();
if (update.ShouldPrompt) ShowUpdatePopup(canClose: update.State != AppUpdateState.Required);

Core.Get<INotificationService>().RequestPermission(allowed => toggle.isOn = allowed); // explain the benefit first
Core.Get<IConnectivityService>().CheckInternet(online => offlineIcon.SetActive(!online));
Core.Get<IConnectivityService>().Changed += online => offlineIcon.SetActive(!online);
int day = Core.Get<ISessionService>().DaysSinceInstall;
```

- **Updates** are controlled by remote config: versions below `update_min_version` must update, versions below `update_latest_version` are invited to.
- **Notifications** are planned when the player leaves and cancelled on return. Write their texts on the *Rules* page.
- **Connectivity** sends one small request to `gstatic.com` after startup. Set another address where Google is not reachable.
- `review_enabled` and `notifications_enabled` switch those features off remotely.


## Remote config

```csharp
float speed = Core.Get<IRemoteConfigService>().GetFloat("enemy_speed", 3.5f);
```

Lookup order: fetched → cached from the last session → defaults in the settings → the fallback in the call. An answer that arrives
after the time limit is used at the next launch, so values never change in the middle of a game.

Keys read by the ads service: `ads_enabled`, `interstitial_interval`, `interstitial_start_level`, `interstitial_first_delay`,
`app_open_on_resume`, `app_open_interval`, `ad_schedule`, `ad_events_detail`, `ad_weak_device_ram`, `ad_break_enabled`, `ad_break_interval`, `ad_<placement>_enabled`.

## Analytics and crash reports

```csharp
var analytics = Core.Get<IAnalyticsService>();
analytics.LevelStart(5);
analytics.LevelFail(5, seconds: 42f, reason: "no_hp");
analytics.LevelComplete(6, seconds: 94.5f, stars: 3, ("score", 15400), ("boosters", 2));

// Your own event: any parameters, text, numbers or true/false
analytics.Log("boss_result", new EventParams
{
    ["boss"] = "golem",
    ["win"] = false,
    ["hp_percent"] = 18
});

// The same on one line, with less garbage: for events sent often during play
analytics.Log("boss_result", ("boss", "golem"), ("win", false), ("hp_percent", 18));

analytics.CurrencySpent("gold", 200, sink: "upgrade_gun", balance: save.Gold);

Core.Get<ICrashService>().SetKey("level", "5");
```

- **Parameters on every event:** set them once with `analytics.SetCommonParameter(("screen", "shop"))`. The package adds `player_level` and `session_no` by itself.
- Sent by the package: `ad_show`, `ad_reward`, `ad_show_failed` (`ad_format`, `placement`, `reason`), `iap_start`, `iap_success`, `iap_fail` (`product`, `product_type`, `price`, `currency`, `reason`),
  `offer_start`, `offer_purchase` (`offer`, `product`, `price`, `currency`, `discount`), `offer_expire`.
- **Where ad revenue is lost:** `ad_loaded`, `ad_load_failed`, `ad_not_ready` (the player pressed the button, but no ad was there), `ad_view`, `ad_closed` (`watch_sec`, `rewarded`).
  Switch them off with *Detailed Events* or the remote key `ad_events_detail`.
- **User properties** set by the package: `active_days`, `ads_watched`, `rewarded_watched`, `iap_count`, `device_tier`, `session_count`, `days_since_install`, `install_date`. `IPlayerStats` gives the same numbers to the game.
- **Install source:** with AppsFlyer, `IAttributionService.Data` holds network, campaign, ad group and creative. The other SDKs get them as `ua_network`, `ua_campaign`, `ua_adgroup`, `ua_creative`.
- **Event routing:** on the *Rules* page, give an SDK only some events, e.g. AppsFlyer only `iap_*` and `level_10`. Ad revenue and purchases are set in the SDK's adapter instead.
- In Google Analytics, parameters appear in reports only after you register them under **Admin > Custom definitions**. Realtime shows them without that.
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
| Google Play Review | 1.8.4 | The store decides whether the dialog appears. iOS needs no SDK |
| Mobile Notifications | 2.5.0 (needs 2.1+) | Switch off *Request Authorization on App Launch* in Project Settings. The iOS part is not compiled yet |
| Receipt Server | no SDK | The address must start with `https://` |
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
