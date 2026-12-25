# Changelog

## Unreleased
- Callback versions of the calls that take time: `ShowRewarded`, `ShowInterstitial`, `ShowAppOpen`, `Purchase`, `RestorePurchases`, `Buy` (offers), `Rate`,
  `RequestPermission`, `CheckInternet`, `ShowPrivacyOptions`. They report a short `AdStatus` or `BuyStatus`. The `Async` methods are unchanged.
- `OnGiveItem`: a clearer name for `SetDelivery`, without the cancellation token. `SetDelivery` still works.
- Fixed: a refunded permanent product stayed owned forever. Own store adapters can implement `IIapOwnership` to support this.
- Fixed: an error of Google Play could end a paid subscription until the next launch.
- Fixed: when the store never answered, every later purchase was refused until the next launch.
- A purchase without a connection to the store reports `NotReady`.

## 0.3.0
- Player numbers as user properties and `IPlayerStats`; install source from AppsFlyer (`IAttributionService`), not yet tried with a real AppsFlyer account.
- Event routing: choose which events an analytics SDK receives.
- Detailed ad events, on by default.
- `HideViewsWhile`, `GetViewHeight` and the components *Hide Ads While Open* and *Banner Area*.
- Phones with little memory load ads one by one and can skip formats; preload order.
- Analytics: common parameters for every event, with `player_level` and `session_no` set by the package.
- Analytics: parameters as a dictionary, `Log("level_result", new EventParams { ["level"] = 12 })`.
- Analytics: short parameter form, `Log("level_result", ("level", 12), ("win", true))`. The standard events take extra parameters.
- Purchase, offer and failed-ad events carry more parameters; new event `iap_success`.
- `IAnalyticsService` and `IAdsService` have two new members each. `IAdsProvider` is unchanged; it may also implement `IAdViewControl`.

## 0.2.0
### Added
- Control Panel and Hub page: setup check, placements, products, offers, experiments, remote config, rules and a live view.
- Release builds stop when the settings contain an error.
- On-device debug panel for development builds.
- Ads: rules by player level, ad breaks with a countdown, AdMob price floors and collapsible banner, Ad Slot, full-screen native ad.
- Experiments, and accumulated ad revenue events.
- Subscriptions, receipt server adapter with a sample Cloudflare Worker, timed offers.
- Sessions, rating prompt, updates, local notifications and connectivity. Adapters for Google Play Review and Unity Mobile Notifications.

### Changed
- *Removes Ads* also works on subscriptions, and ads come back when the subscription ends.
- `IAdsService`, `IIapService`, `IIapProvider` and `IRemoteConfigService` have new members. Own implementations must add them.

### Fixed
- On Android, only one of the Firebase adapters started: they ran Firebase's dependency check at the same time. Analytics and Crashlytics stayed off.
- An analytics or crash SDK that needed longer than the loading screen's limit stayed off for the whole session. It now finishes in the background and receives the events it missed.
- An ad format stopped loading until the next launch when the ad SDK never answered a request.
- An `IServicesStore` or `IServicesClock` registered before the installer was ignored.

## 0.1.0
First version.
