using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>What the services are doing right now: why an ad is blocked, and everything that happened.</summary>
    internal sealed class LiveSection : IServicesSection
    {
        private const float LogRowHeight = 18f;

        private readonly SplitState _split = new(420f) { MinLeft = 320f, MinRight = 260f };
        private readonly HashSet<AdFormat> _visible = new();
        private int _kind; // 0 = all, otherwise MonitorKind + 1
        private bool _problemsOnly;
        private string _search = "";
        private List<MonitorEntry> _paused;
        private Vector2 _adsScroll;
        private Vector2 _logScroll;
        private int _lastCount;

        public string Title => "Live";

        public string Status(ServicesContext context) => Application.isPlaying
            ? $"{ServicesMonitor.Entries.Count} entries{(_paused != null ? " (paused)" : "")}"
            : "Works in Play Mode";

        public void Draw(ServicesContext context)
        {
            if (!Application.isPlaying)
            {
                _visible.Clear();
                _paused = null;
                GameCoreEditorUI.EmptyStateFill("Press Play to see which ads are ready, why one is blocked, and every event that is sent.");
                return;
            }
            if (!Core.IsReady || !Core.TryGet(out IAdsService ads))
            {
                GameCoreEditorUI.EmptyStateFill("Game Services is not installed in the running game.\n\nAdd a Game Services Installer next to the AppBootstrapper.");
                return;
            }

            GameCoreEditorUI.BeginSplit(_split, GameCoreEditorUI.PaneWidth);
            DrawAds(context, ads);
            GameCoreEditorUI.SplitDivider(_split);
            DrawLog();
            GameCoreEditorUI.EndSplit();
        }

        private void DrawAds(ServicesContext context, IAdsService ads)
        {
            if (Core.TryGet(out IConsentService consent))
            {
                ConsentState c = consent.State;
                Rect row = GameCoreEditorUI.PlainRow(0, 24f);
                using (new EditorGUI.DisabledScope(consent.IsFormOpen))
                    if (GUI.Button(GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref row, 100f), 2f, 3f), "Open form", EditorStyles.miniButton))
                        consent.ShowPrivacyOptionsAsync().Forget();
                GUI.Label(row, new GUIContent($"Consent: {c.Status}   ads {Flag(c.CanRequestAds)}   analytics {Flag(c.AnalyticsAllowed)}", $"Personalized ads: {Flag(c.PersonalizedAdsAllowed)}\nAd user data: {Flag(c.AdUserDataAllowed)}"), GameCoreEditorUI.RowLabel);
            }
            Rect state = GameCoreEditorUI.PlainRow(1, 24f);
            ads.NoAds = GUI.Toggle(GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref state, 80f), 2f, 3f), ads.NoAds, " No Ads");
            Rect level = GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref state, 50f), 2f, 3f);
            ads.PlayerLevel = EditorGUI.IntField(level, ads.PlayerLevel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref state, 80f), "Player level", GameCoreEditorUI.RowLabelRight);
            GUI.Label(state, ads.IsInitialized ? "Ads started" : "Ads not started", GameCoreEditorUI.RowLabel);

            Rect header = GameCoreEditorUI.HeaderRow();
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 60f), "", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 140f), "State", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 100f), "Format", GameCoreEditorUI.HeaderLabel);
            GUI.Label(header, "Placement", GameCoreEditorUI.HeaderLabel);

            _adsScroll = EditorGUILayout.BeginScrollView(_adsScroll);
            // The settings the game runs with, which may not be the asset selected above.
            GameServicesSettings settings = Core.TryGet(out GameServicesSettings running) ? running : context.Settings;
            int n = 0;
            foreach (AdFormat format in Enum.GetValues(typeof(AdFormat)))
            {
                List<string> placements = settings.Ads.Placements.Where(p => p != null && p.Format == format && !string.IsNullOrWhiteSpace(p.Id)).Select(p => p.Id).ToList();
                if (placements.Count == 0) placements.Add("debug_" + format.ToString().ToLowerInvariant());
                foreach (string placement in placements) DrawPlacement(ads, format, placement, n++);
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawPlacement(IAdsService ads, AdFormat format, string placement, int n)
        {
            AdBlockReason reason = ads.GetBlockReason(format, placement);
            Rect row = GameCoreEditorUI.PlainRow(n);
            Rect button = GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref row, 60f), 2f, 2f);
            GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, 140f), reason == AdBlockReason.None ? "READY" : ObjectNames.NicifyVariableName(reason.ToString()).ToUpperInvariant(), ReasonColor(reason));
            GUI.Label(GameCoreEditorUI.TakeRight(ref row, 100f), format.ToString(), GameCoreEditorUI.RowLabelMuted);
            GUI.Label(row, placement, GameCoreEditorUI.RowLabel);

            if (!format.IsFullScreen() && _visible.Contains(format))
            {
                if (!GUI.Button(button, "Hide", EditorStyles.miniButton)) return;
                ads.HideView(format);
                _visible.Remove(format);
                return;
            }
            using (new EditorGUI.DisabledScope(reason != AdBlockReason.None))
            {
                if (!GUI.Button(button, "Show", EditorStyles.miniButton)) return;
                switch (format)
                {
                    case AdFormat.Rewarded: ads.ShowRewardedAsync(placement).Forget(); break;
                    case AdFormat.Interstitial: ads.ShowInterstitialAsync(placement).Forget(); break;
                    case AdFormat.AppOpen: ads.ShowAppOpenAsync(placement).Forget(); break;
                    default: if (ads.ShowView(format, placement)) _visible.Add(format); break;
                }
            }
        }

        private void DrawLog()
        {
            GameCoreEditorUI.BeginToolbar();
            string[] kinds = new[] { "All" }.Concat(Enum.GetNames(typeof(MonitorKind))).ToArray();
            _kind = EditorGUILayout.Popup(_kind, kinds, EditorStyles.toolbarPopup, GUILayout.Width(100f));
            _problemsOnly = GameCoreEditorUI.ToolbarToggle(_problemsOnly, "Problems", 64f);
            bool pause = GameCoreEditorUI.ToolbarToggle(_paused != null, "Pause", 48f);
            if (pause != (_paused != null)) _paused = pause ? ServicesMonitor.Entries.ToList() : null;
            if (GameCoreEditorUI.ToolbarButton("Clear", 44f))
            {
                ServicesMonitor.Clear();
                if (_paused != null) _paused.Clear();
            }
            GUILayout.FlexibleSpace();
            _search = GameCoreEditorUI.SearchField(_search, 80f);
            GameCoreEditorUI.EndToolbar();

            IEnumerable<MonitorEntry> source = _paused ?? (IEnumerable<MonitorEntry>)ServicesMonitor.Entries;
            List<MonitorEntry> entries = source.Where(e => (_kind == 0 || (int)e.Kind == _kind - 1) && (!_problemsOnly || e.IsProblem)
                && GameCoreEditorUI.Matches(e.Title + " " + e.Detail, _search)).ToList();

            // Only the visible rows are drawn: the log holds hundreds of entries and repaints all the time.
            Rect area = GUILayoutUtility.GetRect(10f, 10f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var content = new Rect(0f, 0f, Mathf.Max(10f, area.width - 16f), entries.Count * LogRowHeight);
            float bottom = Mathf.Max(0f, content.height - area.height);
            if (Event.current.type == EventType.Repaint)
            {
                // Follow new entries while the view is at the end.
                bool wasAtEnd = _logScroll.y >= Mathf.Max(0f, _lastCount * LogRowHeight - area.height) - LogRowHeight;
                if (entries.Count != _lastCount && wasAtEnd) _logScroll.y = bottom;
                _lastCount = entries.Count;
            }
            _logScroll = GUI.BeginScrollView(area, _logScroll, content);
            int first = Mathf.Clamp(Mathf.FloorToInt(_logScroll.y / LogRowHeight), 0, entries.Count);
            int last = Mathf.Min(entries.Count, first + Mathf.CeilToInt(area.height / LogRowHeight) + 2);
            for (int i = first; i < last; i++)
            {
                MonitorEntry e = entries[i];
                var row = new Rect(0f, i * LogRowHeight, content.width, LogRowHeight);
                if (Event.current.type == EventType.Repaint && (i & 1) == 1) EditorGUI.DrawRect(row, GameCoreEditorUI.RowZebra);
                GUI.Label(GameCoreEditorUI.TakeLeft(ref row, 52f), e.Time.ToString("0.0"), GameCoreEditorUI.RowLabelRight);
                GameCoreEditorUI.TakeLeft(ref row, 6f);
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeLeft(ref row, 88f), e.Kind.ToString(), e.IsProblem ? GameCoreEditorUI.Warn : GameCoreEditorUI.Neutral);
                string text = e.Detail.Length == 0 ? e.Title : e.Title + "   " + e.Detail;
                GUI.Label(row, new GUIContent(text, text), GameCoreEditorUI.RowLabel);
            }
            GUI.EndScrollView();
        }

        private static string Flag(bool on) => on ? "yes" : "no";

        private static Color ReasonColor(AdBlockReason reason)
        {
            if (reason == AdBlockReason.None) return GameCoreEditorUI.Good;
            return reason == AdBlockReason.NotLoaded || reason == AdBlockReason.NotInitialized ? GameCoreEditorUI.Warn : GameCoreEditorUI.Neutral;
        }
    }
}
