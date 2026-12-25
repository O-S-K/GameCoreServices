# GameCore Services — skill notes

Package `com.gamecore.services` (namespace `GameCore.Services`). Requires `com.gamecore.framework` and UniTask.

## Use
- Install `GameServicesInstaller` / `GameServicesInstallerBehaviour`, then run `GameServicesBoot.AddTo(pipeline)` on the loading screen.
- Services: `IConsentService`, `IRemoteConfigService`, `IAnalyticsService`, `ICrashService`, `IAdsService`, `IIapService`,
  `IOfferService`, `IAdBreakService`, `IExperimentService`, `IRevenueTracker`, `ISessionService`, `IReviewService`, `IAppUpdateService`,
  `INotificationService`, `IConnectivityService`, `IPlayerStats`, `IAttributionService`.
- Set the player level once, on `IAdsService.PlayerLevel`; offers and the rating prompt read it there. Call `LevelFinished()` after each level.
- Game code calls the callback methods in `Runtime/ServicesCallbacks.cs` (`ShowRewarded`, `Purchase`...); use the `Async` ones for the full result.
- Never call an SDK from game code. Write or extend an adapter (`IAdsProvider`, `IIapProvider`, `IConsentProvider`, `IAnalyticsProvider`,
  `IRemoteConfigProvider`, `ICrashProvider`).

## Adapters
- One folder per SDK under `Adapters/`, with its own asmdef behind a `GAMECORE_SDK_*` define (added by `Editor/SdkDefines.cs`; UPM SDKs use versionDefines).
- An adapter is a `ServicesAdapter` asset plus an internal provider. It holds no game rules: caps, retries, consent order and delivery live in `Runtime/`.
- Check signatures against the installed SDK before changing an adapter, and note the tested version in the README table.

## Editor
- `Editor/ControlPanel/` is the Hub page. Lists use `ListSection`. A new settings field must be listed in `RulesSection` or have its own page; a test checks this.
- New checks go into `ServicesValidator` (no project access, testable) or `ServicesProject.Check`. Errors stop release builds.
- `ServicesValidator` calls `ServicesAdapter.Install` in a temporary container, so `Install` must only register factories.

## Rules
- Subscriptions: give the benefit while `IsSubscribed` is true, never from the delivery callback.
- Defaults a game may replace are registered with `GameServicesInstaller.RegisterDefault`, not `replaceExisting: false`.
- Firebase allows 25 own user properties. The package uses 12, plus one for each experiment: do not add more without need.
- Never shrink or hide a close button, or make an ad clickable by force. Networks treat it as invalid traffic.
- Never turn on `RewardWithInterstitial` or invent an original price for an offer.
- Give a rewarded item only when `AdResult.Rewarded` is true.
- Call `iap.OnGiveItem` (a shorter `SetDelivery`) after the player's save is loaded. Return true only after the save was written, and store
  `TransactionId` in that same save.
- Never start an SDK before consent. Do not add a second startup path next to `GameServicesBoot`.
- Do not set `Time.timeScale` or `AudioListener.pause` around ads; `AdPauseHandler` restores the previous state.
- Do not forward `Application.logMessageReceived` to `RecordException`: crash SDKs already report uncaught exceptions.
- Only one source may report ad or purchase revenue to a given SDK: set `AnalyticsFeatures`.
- Simulated services must stay behind `SimulatedServices.Allowed`, so no fake store reaches a release build.
- Never rename a shipped product id, placement id or event name.

## Tests
`Tests/EditMode` uses `FakeClock`, which moves time by hand. Add a test for every new rule; never wait in real time.
