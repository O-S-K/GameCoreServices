using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>
    /// Adds a scripting define for every SDK found in the project and removes it when the SDK is deleted, so each adapter
    /// compiles only where its SDK exists. Unity IAP needs no define here: it is a package and uses versionDefines.
    /// </summary>
    internal sealed class SdkDefines : AssetPostprocessor
    {
        private static readonly (string Define, string[] Assemblies)[] Sdks =
        {
            ("GAMECORE_SDK_ADMOB", new[] { "GoogleMobileAds", "GoogleMobileAds.Ump" }),
            ("GAMECORE_SDK_FIREBASE_ANALYTICS", new[] { "Firebase.App", "Firebase.Analytics" }),
            ("GAMECORE_SDK_FIREBASE_CRASHLYTICS", new[] { "Firebase.App", "Firebase.Crashlytics" }),
            ("GAMECORE_SDK_FIREBASE_CONFIG", new[] { "Firebase.App", "Firebase.RemoteConfig" }),
            ("GAMECORE_SDK_APPSFLYER", new[] { "AppsFlyer" }),
            ("GAMECORE_SDK_MAX", new[] { "MaxSdk.Scripts" }),
            ("GAMECORE_SDK_FACEBOOK", new[] { "Facebook.Unity" }),
            ("GAMECORE_SDK_PLAY_REVIEW", new[] { "Google.Play.Review" })
        };

        private static readonly NamedBuildTarget[] Targets = { NamedBuildTarget.Android, NamedBuildTarget.iOS, NamedBuildTarget.Standalone };

        [InitializeOnLoadMethod]
        private static void OnLoad() => EditorApplication.delayCall += Refresh;

        // Runs in the domain that is already loaded, so a deleted SDK is noticed before the next compilation would fail.
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Concat(deleted).Concat(movedFrom).Any(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase)))
                Refresh();
        }

        [MenuItem("GameCore/Services/Refresh Installed SDKs")]
        internal static void Refresh()
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in CompilationPipeline.GetPrecompiledAssemblyPaths(CompilationPipeline.PrecompiledAssemblySources.UserAssembly))
                if (System.IO.File.Exists(path)) present.Add(System.IO.Path.GetFileNameWithoutExtension(path));

            foreach (NamedBuildTarget target in Targets)
            {
                PlayerSettings.GetScriptingDefineSymbols(target, out string[] current);
                string[] next = Apply(current, name => present.Contains(name) || CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(name) != null);
                if (next.SequenceEqual(current)) continue;
                PlayerSettings.SetScriptingDefineSymbols(target, next);
                Debug.Log($"[GameCore.Services] {target.TargetName} SDKs: {string.Join(", ", next.Where(d => d.StartsWith("GAMECORE_SDK_")))}");
            }
        }

        internal static string[] Apply(IEnumerable<string> current, Func<string, bool> exists)
        {
            var result = current.ToList();
            foreach (var (define, assemblies) in Sdks)
            {
                if (!assemblies.All(exists)) result.RemoveAll(d => d == define);
                else if (!result.Contains(define)) result.Add(define);
            }
            return result.ToArray();
        }
    }
}
