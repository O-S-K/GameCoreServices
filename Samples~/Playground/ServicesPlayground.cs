using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services.Samples
{
    /// <summary>
    /// Add this to an empty GameObject in an empty scene and press Play. Without adapters every service is simulated, so no
    /// SDK or account is needed. Add adapter assets to try real SDKs.
    /// </summary>
    public sealed class ServicesPlayground : AppBootstrapper
    {
        [SerializeField] private ServicesAdapter[] _adapters = new ServicesAdapter[0];

        private static readonly AdFormat[] Views = { AdFormat.Banner, AdFormat.MediumRectangle, AdFormat.Native };

        private readonly List<string> _lines = new();
        private readonly HashSet<string> _given = new();
        private readonly HashSet<AdFormat> _visible = new();
        private IAdsService _ads;
        private IIapService _iap;
        private IConsentService _consent;
        private IRemoteConfigService _remote;
        private IAnalyticsService _analytics;
        private ICrashService _crash;
        private IOfferService _offers;
        private IAdBreakService _breaks;
        private int _countdown;
        private System.IDisposable _popup;
        private int _gems;
        private bool _busy;
        private bool _ready;

        protected override void ConfigureRoot(ServiceContainer container)
        {
            var settings = ScriptableObject.CreateInstance<GameServicesSettings>();
            settings.Adapters.AddRange(_adapters);
            settings.Ads.InterstitialStartLevel = 0;
            settings.Ads.FirstInterstitialDelaySeconds = 0;
            settings.Ads.InterstitialIntervalSeconds = 10;
            settings.Ads.AppOpenIntervalSeconds = 5;
            settings.Ads.AppOpenOnResume = true;
            settings.Ads.Placements.Add(new AdPlacement { Id = "free_gems", CooldownSeconds = 5 });
            settings.Ads.Placements.Add(new AdPlacement { Id = "level_end", Format = AdFormat.Interstitial });
            settings.Ads.Placements.Add(new AdPlacement { Id = "app_start", Format = AdFormat.AppOpen });
            settings.Ads.Placements.Add(new AdPlacement { Id = AppOpenOnResume.Placement, Format = AdFormat.AppOpen });
            foreach (AdFormat view in Views) settings.Ads.Placements.Add(new AdPlacement { Id = "demo_" + view, Format = view });
            settings.Products.Add(new IapProduct { Id = "gems_100" });
            settings.Products.Add(new IapProduct { Id = "no_ads", Type = IapProductType.NonConsumable, RemovesAds = true });
            settings.Products.Add(new IapProduct { Id = "vip", Type = IapProductType.Subscription, RemovesAds = true });
            settings.Products.Add(new IapProduct { Id = "gems_100_full_price" });
            settings.Offers.Offers.Add(new OfferDefinition { Id = "starter", ProductId = "gems_100", OriginalProductId = "gems_100_full_price", MinLevel = 2, DurationMinutes = 10 });
            settings.Ads.LevelRules.Add(new AdLevelRule { FromLevel = 0, IntervalSeconds = 10, EveryLevels = 2 });
            settings.Revenue.AdBreak.Enabled = true;
            settings.Revenue.AdBreak.IntervalSeconds = 30;
            container.Install(new GameServicesInstaller(settings));
        }

        protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
        {
            _ads = root.Resolve<IAdsService>();
            _iap = root.Resolve<IIapService>();
            _consent = root.Resolve<IConsentService>();
            _remote = root.Resolve<IRemoteConfigService>();
            _analytics = root.Resolve<IAnalyticsService>();
            _crash = root.Resolve<ICrashService>();
            _analytics.SetCommonParameter(("screen", "playground"));
            _offers = root.Resolve<IOfferService>();
            _breaks = root.Resolve<IAdBreakService>();
            _offers.Started += o => Print($"Offer started: {o.Id}");
            _breaks.Countdown += seconds => _countdown = seconds;
            gameObject.AddComponent<ServicesDebugPanel>();
            _iap.SetDelivery(GiveAsync);

            BootReport report = await root.Resolve<GameServicesBoot>().RunAsync(root.Resolve<IEventBus>(), ct);
            Print(report.ToSummaryString());
            _ready = true;
        }

        // A real game writes the item and the transaction id to its save here, and returns true once it is on disk.
        private UniTask<bool> GiveAsync(IapPurchase purchase, CancellationToken ct)
        {
            if (_given.Add(purchase.TransactionId) && purchase.Product.Id == "gems_100") _gems += 100;
            return UniTask.FromResult(true);
        }

        private void OnGUI()
        {
            // OnGUI draws above the Editor's test ads and form, so step aside while one is open.
            if ((_ads != null && _ads.IsShowing) || (_consent != null && _consent.IsFormOpen)) return;
            float scale = Mathf.Min(Screen.height / 720f, Screen.width / 480f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            GUI.DrawTexture(new Rect(0, 0, 480, 720), Texture2D.whiteTexture, ScaleMode.StretchToFill, false, 0f, new Color(0.1f, 0.11f, 0.15f), 0f, 0f);
            GUILayout.BeginArea(new Rect(20, 10, 440, 700));
            if (!_ready) GUILayout.Label("Starting... (answer the consent form if one is open)");
            else
            {
                ConsentState c = _consent.State;
                GUILayout.Label($"Gems: {_gems}    No Ads: {(_iap.IsOwned("no_ads") ? "owned" : "no")}    VIP: {(_iap.TryGetSubscription("vip", out IapSubscription vip) ? "until " + vip.ExpiresAtUtc.ToLocalTime().ToString("HH:mm") : "no")}");
                GUILayout.Label($"Consent: {c.Status}, ads {OnOff(c.CanRequestAds)}, analytics {OnOff(c.AnalyticsAllowed)}, personalized {OnOff(c.PersonalizedAdsAllowed)}");
            }
            GUI.enabled = _ready && !_busy;

            if (GUILayout.Button("Privacy options (consent form)")) Run(PrivacyAsync());
            GUILayout.Space(6);
            if (GUILayout.Button($"Rewarded ad: +10 gems  [{Reason(AdFormat.Rewarded, "free_gems")}]")) Run(RewardedAsync());
            if (GUILayout.Button($"Interstitial  [{Reason(AdFormat.Interstitial, "level_end")}]")) Run(InterstitialAsync());
            if (GUILayout.Button($"App open  [{Reason(AdFormat.AppOpen, "app_start")}]")) Run(AppOpenAsync());
            GUILayout.BeginHorizontal();
            foreach (AdFormat view in Views) ViewToggle(view);
            if (GUILayout.Toggle(_popup != null, " Popup open") != (_popup != null))
            {
                if (_popup == null) _popup = _ads.HideViewsWhile(); // hides the views above without loading them again
                else
                {
                    _popup.Dispose();
                    _popup = null;
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button($"Finish level {(_ready ? _ads.PlayerLevel : 0)}")) FinishLevel();
            bool playing = _ready && _breaks.IsRunning;
            if (GUILayout.Button(_countdown > 0 ? $"Ad in {_countdown}" : playing ? $"Playing, ad break in {_breaks.SecondsUntilBreak:0}s" : "Start playing (ad breaks)"))
            {
                if (playing) _breaks.Stop();
                else _breaks.Start();
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(6);
            if (_ready && _offers.IsActive("starter") && _offers.TryGetPrices("starter", out OfferPrices offer)
                && GUILayout.Button($"OFFER 100 gems: {offer.Price.PriceText} instead of {offer.Original.PriceText} (-{offer.DiscountPercent}%), {_offers.GetTimeLeft("starter"):mm\\:ss}"))
                Run(BuyOfferAsync());
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Buy 100 gems")) Run(BuyAsync("gems_100"));
            if (GUILayout.Button("Subscribe to VIP (5 min)")) Run(BuyAsync("vip"));
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Buy No Ads (kept after Play Mode)")) Run(BuyAsync("no_ads"));

            if (_ready)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Send test event"))
                {
                    _analytics.Log("playground_test", new EventParams
                    {
                        ["gems"] = _gems,
                        ["source"] = "button"
                    });
                    Print("Event playground_test sent: gems, source + screen, player_level, session_no");
                }
                if (GUILayout.Button(_crash.IsActive ? "Report test error" : "Report test error [crash reports off]"))
                {
                    try { throw new System.InvalidOperationException("Playground test error"); }
                    catch (System.Exception ex) { _crash.RecordException(ex); }
                    Print("Error recorded. It is uploaded at the next start.");
                }
                if (GUILayout.Button("Crash the app")) UnityEngine.Diagnostics.Utils.ForceCrash(UnityEngine.Diagnostics.ForcedCrashCategory.Abort);
                GUILayout.EndHorizontal();
                GUILayout.Label($"Remote config welcome_text: {_remote.GetString("welcome_text", "(not set)")}  ({_remote.GetSource("welcome_text")})");
            }

            GUILayout.Space(6);
            if (_ready)
            {
                bool off = GUILayout.Toggle(!_remote.GetBool(RemoteKeys.AdsEnabled, true), " Remote config turns ads off");
                if (off == _remote.GetBool(RemoteKeys.AdsEnabled, true)) _remote.SetOverride(RemoteKeys.AdsEnabled, off ? "false" : null);
            }
            GUILayout.Label("Simulated services only:");
            SimulatedServices.AdsFailToLoad = GUILayout.Toggle(SimulatedServices.AdsFailToLoad, " Ads fail to load");
            SimulatedServices.PlayerClosesRewardedEarly = GUILayout.Toggle(SimulatedServices.PlayerClosesRewardedEarly, " Player closes the rewarded ad early");
            bool cancel = GUILayout.Toggle(SimulatedServices.PurchaseOutcome == IapStatus.Cancelled, " Player cancels the purchase");
            SimulatedServices.PurchaseOutcome = cancel ? IapStatus.Cancelled : IapStatus.Success;

            GUI.enabled = true;
            GUILayout.Space(6);
            for (int i = _lines.Count - 1; i >= 0; i--) GUILayout.Label(_lines[i]);
            GUILayout.EndArea();
        }

        private void ViewToggle(AdFormat format)
        {
            bool visible = _visible.Contains(format);
            if (GUILayout.Toggle(visible, " " + format) == visible) return;
            if (visible)
            {
                _ads.HideView(format);
                _visible.Remove(format);
                return;
            }
            // Keep the buttons free: below them in portrait, to the right in landscape.
            bool portrait = Screen.height > Screen.width;
            AdViewLayout layout = format switch
            {
                AdFormat.MediumRectangle => AdViewLayout.At(portrait ? AdViewPosition.Bottom : AdViewPosition.TopRight),
                AdFormat.Native => AdViewLayout.At(portrait
                    ? new Rect(Screen.width * 0.1f, Screen.height * 0.1f, Screen.width * 0.8f, Screen.height * 0.22f)
                    : new Rect(Screen.width * 0.6f, Screen.height * 0.15f, Screen.width * 0.36f, Screen.height * 0.4f)),
                _ => AdViewLayout.At(AdViewPosition.Bottom)
            };
            if (_ads.ShowView(format, "demo_" + format, layout)) _visible.Add(format);
            else Print($"{format}: {_ads.GetBlockReason(format, "demo_" + format)}");
        }

        private static string OnOff(bool value) => value ? "on" : "off";

        private string Reason(AdFormat format, string placement)
        {
            if (!_ready) return "starting";
            AdBlockReason reason = _ads.GetBlockReason(format, placement);
            return reason == AdBlockReason.None ? "ready" : reason.ToString();
        }

        private async UniTask PrivacyAsync()
        {
            ConsentState state = await _consent.ShowPrivacyOptionsAsync();
            Print($"Consent form closed: {state.Status}");
        }

        private async UniTask RewardedAsync()
        {
            AdResult result = await _ads.ShowRewardedAsync("free_gems");
            if (result.Rewarded) _gems += 10;
            Print($"Rewarded ad: {result.Status}, rewarded = {result.Rewarded} {result.BlockReason}");
        }

        private async UniTask InterstitialAsync()
        {
            AdResult result = await _ads.ShowInterstitialAsync("level_end");
            Print($"Interstitial: {result.Status} {result.BlockReason}");
        }

        private async UniTask AppOpenAsync()
        {
            AdResult result = await _ads.ShowAppOpenAsync("app_start");
            Print($"App open: {result.Status} {result.BlockReason}");
        }

        private async UniTask BuyAsync(string product)
        {
            IapResult result = await _iap.PurchaseAsync(product);
            if (_ads.NoAds) _visible.Clear();
            Print($"Buy {product}: {result.Status}");
        }

        private async UniTask BuyOfferAsync()
        {
            IapResult result = await _offers.BuyAsync("starter");
            Print($"Offer: {result.Status}");
        }

        private void FinishLevel()
        {
            _analytics.LevelComplete(_ads.PlayerLevel, 30f);
            _ads.LevelFinished();
            _ads.PlayerLevel++; // also starts offers for this level
            Print($"Level finished. Interstitial: {Reason(AdFormat.Interstitial, "level_end")}");
        }

        private void Run(UniTask task) => RunAsync(task).Forget();

        private async UniTaskVoid RunAsync(UniTask task)
        {
            _busy = true;
            try { await task; }
            finally { _busy = false; }
        }

        private void Print(string line)
        {
            _lines.Add(line);
            if (_lines.Count > 6) _lines.RemoveAt(0);
        }
    }
}
