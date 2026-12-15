# GameCore Services — skill notes

Package `com.gamecore.services` (namespace `GameCore.Services`). Requires `com.gamecore.framework` and UniTask.

## Use
- Install `GameServicesInstaller` / `GameServicesInstallerBehaviour`, then run `GameServicesBoot.AddTo(pipeline)` on the loading screen.
- Services: `IConsentService`, `IRemoteConfigService`, `IAnalyticsService`, `ICrashService`, `IAdsService`, `IIapService`.
- Never call an SDK from game code. Write or extend an adapter (`IAdsProvider`, `IIapProvider`, `IConsentProvider`, `IAnalyticsProvider`,
  `IRemoteConfigProvider`, `ICrashProvider`).

## Adapters
- One folder per SDK under `Adapters/`, with its own asmdef behind a `GAMECORE_SDK_*` define (added by `Editor/SdkDefines.cs`; UPM SDKs use versionDefines).
- An adapter is a `ServicesAdapter` asset plus an internal provider. It holds no game rules: caps, retries, consent order and delivery live in `Runtime/`.
- Check signatures against the installed SDK before changing an adapter, and note the tested version in the README table.

## Rules
- Give a rewarded item only when `AdResult.Rewarded` is true.
- Call `IIapService.SetDelivery` after the player's save is loaded. Return true only after the save was written, and store
  `TransactionId` in that same save.
- Never start an SDK before consent. Do not add a second startup path next to `GameServicesBoot`.
- Do not set `Time.timeScale` or `AudioListener.pause` around ads; `AdPauseHandler` restores the previous state.
- Do not forward `Application.logMessageReceived` to `RecordException`: crash SDKs already report uncaught exceptions.
- Only one source may report ad or purchase revenue to a given SDK: set `AnalyticsFeatures`.
- Simulated services must stay behind `SimulatedServices.Allowed`, so no fake store reaches a release build.
- Never rename a shipped product id, placement id or event name.

## Tests
`Tests/EditMode` uses `FakeClock`, which moves time by hand. Add a test for every new rule; never wait in real time.
