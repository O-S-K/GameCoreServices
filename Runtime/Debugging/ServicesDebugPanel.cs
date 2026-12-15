using UnityEngine;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
#endif

namespace GameCore.Services
{
    /// <summary>
    /// On-device panel for testers: why an ad is blocked, test purchases, remote config overrides and the event log. Opens with
    /// the corner button or a tap with three fingers. Removes itself in release builds.
    /// </summary>
    [AddComponentMenu("GameCore/Services Debug Panel")]
    public sealed class ServicesDebugPanel : MonoBehaviour
    {
        [Tooltip("Keep the panel when another scene is loaded.")]
        [SerializeField] private bool _dontDestroyOnLoad = true;
        [Tooltip("Corner of the button, 0 to 1 from the top left.")]
        [SerializeField] private Vector2 _buttonPosition = new(1f, 0.25f);

#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        private void Awake() => Destroy(this);
#else
        private enum Tab { Ads, Purchases, Config, Log }

        private static readonly string[] s_Tabs = Enum.GetNames(typeof(Tab));
        private static readonly AdFormat[] s_Formats = (AdFormat[])Enum.GetValues(typeof(AdFormat));

        private readonly HashSet<AdFormat> _visible = new();
        private readonly Dictionary<string, string> _drafts = new();
        private Tab _tab;
        private Vector2 _scroll;
        private bool _open;
        private bool _problemsOnly;
        private string _message = "";
        private string _newKey = "";
        private GUIStyle _text;

        private void Awake()
        {
            if (!SimulatedServices.Allowed) { Destroy(this); return; }
            if (_dontDestroyOnLoad && transform.parent == null) DontDestroyOnLoad(gameObject);
        }

#if ENABLE_LEGACY_INPUT_MANAGER
        private void Update()
        {
            if (Input.touchCount == 3 && Input.GetTouch(2).phase == TouchPhase.Began) _open = !_open;
        }
#endif

        private void OnGUI()
        {
            if (!Core.IsReady || !Core.TryGet(out IAdsService ads)) return;
            // OnGUI draws above the Editor's test ads and consent form, so step aside.
            if (ads.IsShowing || (Core.TryGet(out IConsentService consent) && consent.IsFormOpen)) return;

            float scale = Mathf.Max(1f, Mathf.Min(Screen.width, Screen.height) / 400f);
            Matrix4x4 matrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            GUI.depth = -2000; // not restored: Unity sorts the next frame by the last value
            _text ??= new GUIStyle(GUI.skin.label) { wordWrap = true };

            // Safe area in GUI units, origin at the top left.
            Rect safe = Screen.safeArea;
            var area = new Rect(safe.x / scale, (Screen.height - safe.yMax) / scale, safe.width / scale, safe.height / scale);
            if (_open) DrawPanel(area, ads, consent);
            else if (GUI.Button(new Rect(area.x + (area.width - 44f) * _buttonPosition.x, area.y + (area.height - 30f) * _buttonPosition.y, 44f, 30f), "SVC")) _open = true;

            GUI.matrix = matrix;
        }

        private void DrawPanel(Rect area, IAdsService ads, IConsentService consent)
        {
            Color old = GUI.color;
            GUI.color = new Color(0.08f, 0.09f, 0.12f, 0.96f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = old;

            GUILayout.BeginArea(new Rect(area.x + 6f, area.y + 6f, area.width - 12f, area.height - 12f));
            GUILayout.BeginHorizontal();
            var tab = (Tab)GUILayout.Toolbar((int)_tab, s_Tabs, GUILayout.Height(32f));
            if (GUILayout.Button("X", GUILayout.Width(36f), GUILayout.Height(32f))) _open = false;
            GUILayout.EndHorizontal();
            if (_message.Length > 0) GUILayout.Label(_message, _text);

            _scroll = GUILayout.BeginScrollView(_scroll);
            switch (_tab)
            {
                case Tab.Ads: DrawAds(ads, consent); break;
                case Tab.Purchases: DrawPurchases(); break;
                case Tab.Config: DrawConfig(); break;
                default: DrawLog(); break;
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            if (tab == _tab) return;
            _tab = tab; // at the end: the tabs have different controls
            _scroll = Vector2.zero;
        }

        // ------------------------------------------------------------------------------------------------- ads

        private void DrawAds(IAdsService ads, IConsentService consent)
        {
            if (consent != null)
            {
                ConsentState c = consent.State;
                GUILayout.Label($"Consent {c.Status}: ads {Flag(c.CanRequestAds)}, analytics {Flag(c.AnalyticsAllowed)}, ad data {Flag(c.AdUserDataAllowed)}, personalized {Flag(c.PersonalizedAdsAllowed)}", _text);
                if (Button("Open consent form")) Run(async () => $"Consent: {(await consent.ShowPrivacyOptionsAsync()).Status}");
            }

            GUILayout.BeginHorizontal();
            ads.NoAds = GUILayout.Toggle(ads.NoAds, " No Ads", GUILayout.Height(28f));
            GUILayout.FlexibleSpace();
            GUILayout.Label($"Level {ads.PlayerLevel}");
            if (GUILayout.Button("-", GUILayout.Width(34f), GUILayout.Height(28f))) ads.PlayerLevel = Mathf.Max(0, ads.PlayerLevel - 1);
            if (GUILayout.Button("+", GUILayout.Width(34f), GUILayout.Height(28f))) ads.PlayerLevel++;
            GUILayout.EndHorizontal();

            Core.TryGet(out GameServicesSettings settings);
            foreach (AdFormat format in s_Formats)
            {
                GUILayout.Space(6f);
                bool any = false;
                if (settings != null)
                    foreach (AdPlacement placement in settings.Ads.Placements)
                        if (placement != null && placement.Format == format && !string.IsNullOrWhiteSpace(placement.Id))
                        {
                            DrawPlacement(ads, format, placement.Id);
                            any = true;
                        }
                if (!any) DrawPlacement(ads, format, "debug_" + format.ToString().ToLowerInvariant());
            }
        }

        private void DrawPlacement(IAdsService ads, AdFormat format, string placement)
        {
            AdBlockReason reason = ads.GetBlockReason(format, placement);
            bool visible = !format.IsFullScreen() && _visible.Contains(format);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{format}\n{placement}: {(reason == AdBlockReason.None ? "ready" : reason.ToString())}", _text);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && (visible || reason == AdBlockReason.None);
            if (GUILayout.Button(visible ? "Hide" : "Show", GUILayout.Width(64f), GUILayout.Height(34f)))
            {
                if (visible)
                {
                    ads.HideView(format);
                    _visible.Remove(format);
                }
                else Show(ads, format, placement);
            }
            GUI.enabled = enabled;
            GUILayout.EndHorizontal();
        }

        private void Show(IAdsService ads, AdFormat format, string placement)
        {
            switch (format)
            {
                case AdFormat.Rewarded: Run(async () => Describe(await ads.ShowRewardedAsync(placement))); break;
                case AdFormat.Interstitial: Run(async () => Describe(await ads.ShowInterstitialAsync(placement))); break;
                case AdFormat.AppOpen: Run(async () => Describe(await ads.ShowAppOpenAsync(placement))); break;
                default:
                    if (ads.ShowView(format, placement)) _visible.Add(format);
                    else _message = $"{format}: {ads.GetBlockReason(format, placement)}";
                    break;
            }
        }

        private static string Describe(AdResult result) => result.Status switch
        {
            AdResultStatus.Shown => $"Ad shown, rewarded: {Flag(result.Rewarded)}",
            AdResultStatus.Blocked => $"Blocked: {result.BlockReason}",
            _ => $"Failed: {result.Error}"
        };

        // ------------------------------------------------------------------------------------------------- purchases

        private void DrawPurchases()
        {
            if (!Core.TryGet(out IIapService iap) || !Core.TryGet(out GameServicesSettings settings))
            {
                GUILayout.Label("Purchases are not installed.", _text);
                return;
            }
            GUILayout.Label(iap.IsReady ? "Store ready" : "Store not connected", _text);
            foreach (IapProduct product in settings.Products)
            {
                if (product == null) continue;
                string price = iap.TryGetPrice(product.Id, out IapPrice p) ? p.PriceText : "no price";
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{product.Id}\n{product.Type}, {price}{(iap.IsOwned(product.Id) ? ", owned" : iap.IsSubscribed(product.Id) ? ", subscribed" : "")}", _text);
                string id = product.Id;
                if (GUILayout.Button("Buy", GUILayout.Width(64f), GUILayout.Height(34f)))
                    Run(async () =>
                    {
                        IapResult result = await iap.PurchaseAsync(id);
                        return $"{id}: {result.Status} {result.Error}";
                    });
                GUILayout.EndHorizontal();
            }
            if (Button("Restore purchases")) Run(async () => $"Restore: {Flag(await iap.RestoreAsync())}");
        }

        // ------------------------------------------------------------------------------------------------- remote config

        private void DrawConfig()
        {
            if (!Core.TryGet(out IRemoteConfigService remote))
            {
                GUILayout.Label("Remote config is not installed.", _text);
                return;
            }
            GUILayout.BeginHorizontal();
            _newKey = GUILayout.TextField(_newKey, GUILayout.Height(28f));
            if (GUILayout.Button("Add key", GUILayout.Width(80f), GUILayout.Height(28f)) && !string.IsNullOrWhiteSpace(_newKey))
            {
                remote.SetOverride(_newKey.Trim(), "");
                _newKey = "";
            }
            GUILayout.EndHorizontal();

            foreach (var (key, value, source) in remote.GetAll())
            {
                GUILayout.Label($"{key}  ({source})", _text);
                GUILayout.BeginHorizontal();
                string draft = GUILayout.TextField(_drafts.TryGetValue(key, out string typed) ? typed : value ?? "", GUILayout.Height(28f));
                if (draft != value) _drafts[key] = draft;
                if (GUILayout.Button("Set", GUILayout.Width(50f), GUILayout.Height(28f)))
                {
                    remote.SetOverride(key, draft);
                    _drafts.Remove(key);
                }
                if (GUILayout.Button("Reset", GUILayout.Width(56f), GUILayout.Height(28f)))
                {
                    remote.SetOverride(key, null);
                    _drafts.Remove(key);
                }
                GUILayout.EndHorizontal();
            }
        }

        // ------------------------------------------------------------------------------------------------- log

        private void DrawLog()
        {
            GUILayout.BeginHorizontal();
            _problemsOnly = GUILayout.Toggle(_problemsOnly, " Problems only", GUILayout.Height(28f));
            if (GUILayout.Button("Clear", GUILayout.Width(64f), GUILayout.Height(28f))) ServicesMonitor.Clear();
            GUILayout.EndHorizontal();

            IReadOnlyList<MonitorEntry> entries = ServicesMonitor.Entries;
            for (int i = entries.Count - 1, shown = 0; i >= 0 && shown < 100; i--)
            {
                MonitorEntry e = entries[i];
                if (_problemsOnly && !e.IsProblem) continue;
                shown++;
                Color old = GUI.contentColor;
                if (e.IsProblem) GUI.contentColor = new Color(1f, 0.78f, 0.35f);
                GUILayout.Label($"{e.Time:0.0}  {e.Kind}: {e.Title}  {e.Detail}", _text);
                GUI.contentColor = old;
            }
        }

        // ------------------------------------------------------------------------------------------------- helpers

        private static bool Button(string text) => GUILayout.Button(text, GUILayout.Height(32f));
        private static string Flag(bool on) => on ? "yes" : "no";

        private void Run(Func<UniTask<string>> work) => RunAsync(work).Forget();

        private async UniTaskVoid RunAsync(Func<UniTask<string>> work)
        {
            _message = "...";
            try { _message = await work(); }
            catch (Exception ex) { _message = ex.Message; }
        }
#endif
    }
}
