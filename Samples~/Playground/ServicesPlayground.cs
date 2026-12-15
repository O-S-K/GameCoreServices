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
            container.Install(new GameServicesInstaller(settings));
        }

        protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
        {
            _ads = root.Resolve<IAdsService>();
            _iap = root.Resolve<IIapService>();
            _consent = root.Resolve<IConsentService>();
            _remote = root.Resolve<IRemoteConfigService>();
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
            GUILayout.BeginArea(new Rect(20, 10, 440, 700));
            if (!_ready) GUILayout.Label("Starting... (answer the consent form if one is open)");
            else
            {
                ConsentState c = _consent.State;
                GUILayout.Label($"Gems: {_gems}    No Ads: {(_iap.IsOwned("no_ads") ? "owned" : "no")}");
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
            GUILayout.EndHorizontal();
            GUILayout.Space(6);
            if (GUILayout.Button("Buy 100 gems")) Run(BuyAsync("gems_100"));
            if (GUILayout.Button("Buy No Ads (kept after Play Mode)")) Run(BuyAsync("no_ads"));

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
            if (_lines.Count > 8) _lines.RemoveAt(0);
        }
    }
}
