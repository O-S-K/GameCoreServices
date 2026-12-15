# Changelog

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
