using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>An adapter this package knows, or one the project defines itself. Type is null while its SDK is not installed.</summary>
    internal sealed class AdapterInfo
    {
        public string TypeName;
        public string Title;
        public string Sdk;
        public string Purpose;
        public Type Type;
        /// <summary>Compiled without any SDK, so the game has to choose it: it is never added by itself.</summary>
        public bool Optional;
    }

    /// <summary>Finds and creates the settings and adapter assets of the project.</summary>
    internal static class ServicesProject
    {
        public const string DefaultFolder = "Assets/_Game/Configs";
        private const string NoSdk = "No SDK";

        private static readonly (string Type, string Title, string Sdk, string Purpose)[] Known =
        {
            ("GoogleConsentAdapter", "Google Consent (UMP)", "Google Mobile Ads", "Consent form"),
            ("AdMobAdapter", "AdMob", "Google Mobile Ads", "Ads"),
            ("MaxAdapter", "AppLovin MAX", "AppLovin MAX", "Ads"),
            ("UnityIapAdapter", "Unity IAP", "com.unity.purchasing 5+", "Purchases"),
            ("FirebaseAnalyticsAdapter", "Firebase Analytics", "Firebase Analytics", "Analytics"),
            ("FirebaseCrashlyticsAdapter", "Firebase Crashlytics", "Firebase Crashlytics", "Crash reports"),
            ("FirebaseRemoteConfigAdapter", "Firebase Remote Config", "Firebase Remote Config", "Remote config"),
            ("AppsFlyerAdapter", "AppsFlyer", "AppsFlyer", "Attribution"),
            ("FacebookAdapter", "Facebook", "Facebook SDK", "Attribution"),
            ("TikTokAdapter", "TikTok", "TikTok Business SDK + sample 'TikTok Adapter'", "Attribution"),
            ("AppleTrackingAdapter", "iOS Tracking Prompt", NoSdk, "Consent on iOS"),
            ("ReceiptServerAdapter", "Receipt Server", NoSdk, "Purchases"),
            ("GooglePlayReviewAdapter", "Google Play Review", "Google Play In-App Review", "Rating dialog"),
            ("MobileNotificationsAdapter", "Mobile Notifications", "com.unity.mobile.notifications 2.1+", "Reminders")
        };

        public static List<AdapterInfo> GetAdapters()
        {
            List<Type> types = TypeCache.GetTypesDerivedFrom<ServicesAdapter>()
                .Where(t => !t.IsAbstract && t.Assembly.GetName().Name.IndexOf("Test", StringComparison.Ordinal) < 0).ToList();

            var result = Known.Select(k => new AdapterInfo
            {
                TypeName = k.Type, Title = k.Title, Sdk = k.Sdk, Purpose = k.Purpose, Type = types.FirstOrDefault(t => t.Name == k.Type), Optional = k.Sdk == NoSdk
            }).ToList();

            foreach (Type type in types.Where(t => Known.All(k => k.Type != t.Name)).OrderBy(t => t.Name))
            {
                string title = type.GetCustomAttribute<GameCoreSettingsAttribute>()?.Title;
                result.Add(new AdapterInfo { TypeName = type.Name, Title = string.IsNullOrEmpty(title) ? ObjectNames.NicifyVariableName(type.Name) : title, Sdk = "Installed", Purpose = "", Type = type, Optional = true });
            }
            return result;
        }

        public static List<GameServicesSettings> FindSettings() => Find<GameServicesSettings>(typeof(GameServicesSettings));

        public static List<ServicesAdapter> FindAdapterAssets() =>
            GetAdapters().Where(a => a.Type != null).SelectMany(a => Find<ServicesAdapter>(a.Type)).Distinct().ToList();

        private static List<T> Find<T>(Type type) where T : ScriptableObject => AssetDatabase.FindAssets("t:" + type.Name)
            .Select(guid => AssetDatabase.LoadAssetAtPath(AssetDatabase.GUIDToAssetPath(guid), type) as T)
            .Where(a => a != null && a.GetType() == type).ToList();

        // ------------------------------------------------------------------------------------------------- checks

        /// <summary>The settings check plus what can only be seen in the project, such as a missing Firebase file.</summary>
        public static List<FoundProblem> Check(GameServicesSettings settings)
        {
            var used = new HashSet<ServicesAdapter>(FindSettings().SelectMany(s => s.Adapters).Where(a => a != null));
            List<FoundProblem> found = ServicesValidator.Check(settings, FindAdapterAssets().Where(a => !used.Contains(a)).ToList());

            ServicesAdapter firebase = settings.Adapters.FirstOrDefault(a => a != null && a.GetType().Name.StartsWith("Firebase", StringComparison.Ordinal));
            if (firebase != null)
            {
                bool ios = EditorUserBuildSettings.activeBuildTarget == BuildTarget.iOS;
                string file = ios ? "GoogleService-Info" : "google-services";
                bool exists = AssetDatabase.FindAssets(file).Select(AssetDatabase.GUIDToAssetPath)
                    .Any(p => System.IO.Path.GetFileName(p) == file + (ios ? ".plist" : ".json"));
                if (!exists) found.Add(new FoundProblem(ProblemLevel.Error, $"Firebase needs {file}{(ios ? ".plist" : ".json")} from the Firebase console somewhere in Assets.", firebase));
            }

            ServicesAdapter facebook = settings.Adapters.FirstOrDefault(a => a != null && a.GetType().Name == "FacebookAdapter");
            if (facebook != null && !HasFacebookAppId())
                found.Add(new FoundProblem(ProblemLevel.Error, "The Facebook app id is not set. Open Facebook > Edit Settings.", facebook));

            return found.OrderByDescending(p => p.Level).ToList();
        }

        // Read from the asset: the SDK's own property would create the asset as a side effect.
        private static bool HasFacebookAppId()
        {
            foreach (string guid in AssetDatabase.FindAssets("FacebookSettings t:ScriptableObject"))
            {
                var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset == null || asset.GetType().Name != "FacebookSettings") continue;
                SerializedProperty ids = new SerializedObject(asset).FindProperty("appIds");
                if (ids == null || !ids.isArray) return true; // unknown SDK version: do not guess
                for (int i = 0; i < ids.arraySize; i++)
                {
                    string id = ids.GetArrayElementAtIndex(i).stringValue;
                    if (!string.IsNullOrWhiteSpace(id) && id.Trim() != "0") return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------------------------------------- creation

        public static GameServicesSettings CreateSettings()
        {
            var settings = ScriptableObject.CreateInstance<GameServicesSettings>();
            AssetDatabase.CreateAsset(settings, AssetDatabase.GenerateUniqueAssetPath(EnsureFolder(DefaultFolder) + "/GameServicesSettings.asset"));
            AssetDatabase.SaveAssets();
            return settings;
        }

        /// <summary>Uses the existing asset of this type when there is one, and lists it in the settings.</summary>
        public static ServicesAdapter AddAdapter(GameServicesSettings settings, Type type)
        {
            ServicesAdapter adapter = Find<ServicesAdapter>(type).FirstOrDefault();
            if (adapter == null)
            {
                string folder = System.IO.Path.GetDirectoryName(AssetDatabase.GetAssetPath(settings))?.Replace('\\', '/');
                if (string.IsNullOrEmpty(folder)) folder = EnsureFolder(DefaultFolder);
                adapter = (ServicesAdapter)ScriptableObject.CreateInstance(type);
                AssetDatabase.CreateAsset(adapter, AssetDatabase.GenerateUniqueAssetPath($"{folder}/{type.Name}.asset"));
            }
            if (settings.Adapters.Contains(adapter)) return adapter;

            var serialized = new SerializedObject(settings);
            SerializedProperty list = serialized.FindProperty("Adapters");
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = adapter;
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
            return adapter;
        }

        /// <summary>Adds an adapter for every installed SDK. Only one ads SDK can be used, so it asks when several are installed.</summary>
        public static void AddAllInstalled(GameServicesSettings settings)
        {
            List<AdapterInfo> missing = GetAdapters().Where(a => a.Type != null && !a.Optional && settings.Adapters.All(x => x == null || x.GetType() != a.Type)).ToList();
            bool hasAds = settings.Adapters.Any(a => a != null && Provides(a.GetType(), typeof(IAdsProvider)));
            List<AdapterInfo> ads = missing.Where(a => Provides(a.Type, typeof(IAdsProvider))).ToList();
            AdapterInfo chosen = hasAds ? null : ads.FirstOrDefault();
            if (!hasAds && ads.Count > 1 && !Application.isBatchMode
                && !EditorUtility.DisplayDialog("Ads SDK", "Several ads SDKs are installed and only one can be used. Which one?", ads[0].Title, ads[1].Title))
                chosen = ads[1];

            foreach (AdapterInfo info in missing)
                if (!ads.Contains(info) || info == chosen) AddAdapter(settings, info.Type);
        }

        private static bool Provides(Type adapterType, Type contract)
        {
            var probe = (ServicesAdapter)ScriptableObject.CreateInstance(adapterType);
            try { return ServicesValidator.ContractsOf(probe).Contains(contract); }
            catch (Exception) { return false; }
            finally { UnityEngine.Object.DestroyImmediate(probe); }
        }

        private static string EnsureFolder(string path)
        {
            string[] parts = path.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
            return path;
        }
    }
}
