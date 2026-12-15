using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
#if UNITY_ANDROID
using UnityEditor.Android;
#endif

namespace GameCore.Services.Editor
{
    /// <summary>
    /// Firebase and Facebook start collecting as soon as the app opens, before any consent form. This writes "off until told
    /// otherwise" into the built app; the adapters turn collection on after the player agreed. Only SDKs whose adapter asset
    /// exists in the project are touched.
    /// </summary>
    internal sealed class CollectionDefaults
#if UNITY_ANDROID
        : IPostGenerateGradleAndroidProject
#elif UNITY_IOS
        : IPostprocessBuildWithReport
#endif
    {
        private static readonly (string Adapter, string[] Android, string[] Ios)[] Sdks =
        {
            ("FirebaseAnalyticsAdapter", new[] { "firebase_analytics_collection_enabled" }, new[] { "FIREBASE_ANALYTICS_COLLECTION_ENABLED" }),
            ("FirebaseCrashlyticsAdapter", new[] { "firebase_crashlytics_collection_enabled" }, new[] { "FirebaseCrashlyticsCollectionEnabled" }),
            ("FacebookAdapter", new[] { "com.facebook.sdk.AutoLogAppEventsEnabled", "com.facebook.sdk.AdvertiserIDCollectionEnabled" },
                new[] { "FacebookAutoLogAppEventsEnabled", "FacebookAdvertiserIDCollectionEnabled" })
        };

        private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

        // After the SDKs' own build steps, which write their settings into the same files.
        public int callbackOrder => 1000;

#if UNITY_ANDROID
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string file = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            string[] keys = Installed().SelectMany(s => s.Android).ToArray();
            if (keys.Length == 0 || !File.Exists(file)) return;
            XDocument manifest = XDocument.Load(file);
            SetOff(manifest, keys);
            manifest.Save(file);
            Debug.Log($"[GameCore.Services] Off until consent: {string.Join(", ", keys)}");
        }
#elif UNITY_IOS
        public void OnPostprocessBuild(BuildReport report)
        {
            string file = Path.Combine(report.summary.outputPath, "Info.plist");
            string[] keys = Installed().SelectMany(s => s.Ios).ToArray();
            if (keys.Length == 0 || !File.Exists(file)) return;
            var plist = new UnityEditor.iOS.Xcode.PlistDocument();
            plist.ReadFromFile(file);
            foreach (string key in keys) plist.root.SetBoolean(key, false);
            plist.WriteToFile(file);
        }
#endif

        private static IEnumerable<(string Adapter, string[] Android, string[] Ios)> Installed() =>
            Sdks.Where(s => AssetDatabase.FindAssets("t:" + s.Adapter).Length > 0);

        internal static void SetOff(XDocument manifest, IEnumerable<string> keys)
        {
            XElement root = manifest.Root;
            XElement app = root.Element("application");
            if (app == null) root.Add(app = new XElement("application"));
            if (root.GetNamespaceOfPrefix("android") == null) root.SetAttributeValue(XNamespace.Xmlns + "android", Android.NamespaceName);
            foreach (string key in keys)
            {
                XElement entry = app.Elements("meta-data").FirstOrDefault(e => (string)e.Attribute(Android + "name") == key);
                if (entry == null) app.Add(entry = new XElement("meta-data", new XAttribute(Android + "name", key)));
                entry.SetAttributeValue(Android + "value", "false");
            }
        }
    }
}
