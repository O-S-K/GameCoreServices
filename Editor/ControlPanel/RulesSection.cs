using System.Linq;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>Topics on the left, the fields of one topic on the right.</summary>
    internal sealed class RulesSection : IServicesSection
    {
        private sealed class Topic
        {
            public string Title;
            public string About;
            /// <summary>A bool that says whether the topic is on, or null.</summary>
            public string Switch;
            /// <summary>Fields, or a whole object of which every field is drawn.</summary>
            public string[] Fields;
        }

        private static readonly Topic[] s_Topics =
        {
            new() { Title = "Startup", About = "How long the loading screen may wait for each service. Late answers are used as soon as they arrive, or at the next launch.",
                Fields = new[] { "ConsentTimeoutSeconds", "RemoteConfigTimeoutSeconds", "AnalyticsTimeoutSeconds", "CrashReportsWithoutConsent", "SimulateMissingServices" } },
            new() { Title = "Interstitials", Switch = "Ads.Enabled", About = "When an interstitial is allowed. Level rules replace the interval as the player advances, so new players see fewer ads.",
                Fields = new[] { "Ads.Enabled", "Ads.InterstitialStartLevel", "Ads.FirstInterstitialDelaySeconds", "Ads.InterstitialIntervalSeconds", "Ads.LevelRules" } },
            new() { Title = "Rewarded and loading", About = "What happens when no rewarded ad is ready, and how failed loads are repeated.",
                Fields = new[] { "Ads.RewardWithInterstitial", "Ads.PreloadOrder", "Ads.NativeRefreshSeconds", "Ads.RetryInitialSeconds", "Ads.RetryMaxSeconds" } },
            new() { Title = "Weak phones", About = "Phones with little memory. Loading several ads next to the game can make the system close it.", Fields = new[] { "Ads.WeakDevice" } },
            new() { Title = "Ad events", Switch = "Ads.DetailedEvents", About = "Shows where ad revenue is lost: ads that did not load, were not ready when the player pressed the button, or were closed early.",
                Fields = new[] { "Ads.DetailedEvents" } },
            new() { Title = "Event routing", About = "Which analytics SDK receives which events. SDKs without a route receive everything.", Fields = new[] { "Analytics.Routes" } },
            new() { Title = "App open ads", Switch = "Ads.AppOpenOnResume", About = "An ad when the player comes back to the game.",
                Fields = new[] { "Ads.AppOpenOnResume", "Ads.AppOpenMinAwaySeconds", "Ads.AppOpenIntervalSeconds" } },
            new() { Title = "Ad breaks", Switch = "Revenue.AdBreak.Enabled", About = "An interstitial during long play, always after a visible countdown. Set IAdBreakService.Hold during a boss fight or a cutscene.",
                Fields = new[] { "Revenue.AdBreak" } },
            new() { Title = "Revenue events", About = "Ad revenue of each player, added up and sent as events. Campaigns can then look for players who bring that much.",
                Fields = new[] { "Revenue.RevenueBatchUsd", "Revenue.RevenueBatchEvent", "Revenue.Milestones" } },
            new() { Title = "Offers", About = "Shared by all offers. The offers themselves are on their own page.", Fields = new[] { "Offers.MaxAutoStarted" } },
            new() { Title = "Rating prompt", Switch = "LiveOps.Review.Enabled", About = "Conditions before the store's rating dialog may open. Ask after a success, never from a button.", Fields = new[] { "LiveOps.Review" } },
            new() { Title = "Updates", Switch = "LiveOps.Update.Enabled", About = "Remote config decides which versions must update and which are only invited to.", Fields = new[] { "LiveOps.Update" } },
            new() { Title = "Notifications", Switch = "LiveOps.Notifications.Enabled", About = "Reminders planned when the player leaves and cancelled when the player returns.", Fields = new[] { "LiveOps.Notifications" } },
            new() { Title = "Connection", Switch = "LiveOps.Connectivity.Enabled", About = "Tells the game when the internet is really gone, not only the Wi-Fi.", Fields = new[] { "LiveOps.Connectivity" } },
            new() { Title = "Store and sessions", About = "The App Store id is needed to open the store page on iOS.", Fields = new[] { "LiveOps.AppStoreId", "LiveOps.SessionTimeoutMinutes" } }
        };

        /// <summary>For the test that keeps every setting reachable.</summary>
        internal static string[] AllFields => s_Topics.SelectMany(t => t.Fields).ToArray();

        private readonly SplitState _split = new(210f) { MinLeft = 170f, MinRight = 320f };
        private Vector2 _listScroll;
        private Vector2 _detailScroll;
        private int _selected;

        public string Title => "Rules";
        public string Status(ServicesContext context) => s_Topics[_selected].Title;

        public void Draw(ServicesContext context)
        {
            GameCoreEditorUI.BeginSplit(_split, GameCoreEditorUI.PaneWidth);
            _listScroll = EditorGUILayout.BeginScrollView(_listScroll);
            int picked = _selected;
            for (int i = 0; i < s_Topics.Length; i++)
            {
                Rect row = GameCoreEditorUI.Row(i, i == _selected, out bool clicked, 24f);
                if (clicked) picked = i;
                if (s_Topics[i].Switch != null)
                {
                    bool on = context.Serialized.FindProperty(s_Topics[i].Switch).boolValue;
                    GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, 44f), on ? "ON" : "OFF", on ? GameCoreEditorUI.Good : GameCoreEditorUI.Neutral);
                }
                GUI.Label(row, s_Topics[i].Title, GameCoreEditorUI.RowLabel);
            }
            EditorGUILayout.EndScrollView();

            GameCoreEditorUI.SplitDivider(_split);
            DrawTopic(context, s_Topics[_selected]);
            GameCoreEditorUI.EndSplit();

            if (picked == _selected) return;
            _selected = picked;
            _detailScroll = Vector2.zero;
            GUI.FocusControl(null);
            GUIUtility.ExitGUI(); // the other topic has other controls
        }

        private void DrawTopic(ServicesContext context, Topic topic)
        {
            _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll);
            GUILayout.Space(6f);
            GUILayout.Label(topic.Title, GameCoreEditorUI.Title);
            GUILayout.Label(topic.About, GameCoreEditorUI.WrapMini);
            GUILayout.Space(6f);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 210f;
            foreach (string path in topic.Fields)
            {
                SerializedProperty field = context.Serialized.FindProperty(path);
                if (field.propertyType == SerializedPropertyType.Generic && !field.isArray) ServicesSections.DrawChildren(field);
                else EditorGUILayout.PropertyField(field, true);
            }
            EditorGUIUtility.labelWidth = labelWidth;
            if (topic.Title == "Rewarded and loading" && context.Settings.Ads.RewardWithInterstitial)
                EditorGUILayout.HelpBox("AdMob and other networks allow rewards only for rewarded ads, and can suspend the account. Check the rules of your network first.", MessageType.Warning);
            GUILayout.Space(8f);
            EditorGUILayout.EndScrollView();
        }
    }
}
