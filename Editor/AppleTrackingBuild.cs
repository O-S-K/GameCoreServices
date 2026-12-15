#if UNITY_IOS
using System.IO;
using GameCore.Services.AppleTracking;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;

namespace GameCore.Services.Editor
{
    /// <summary>iOS stops the app when it asks for tracking without a message in Info.plist, so the build adds it.</summary>
    internal sealed class AppleTrackingBuild : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => 100;

        public void OnPreprocessBuild(BuildReport report)
        {
            AppleTrackingAdapter adapter = Find();
            if (adapter != null && string.IsNullOrWhiteSpace(adapter.Message))
                throw new BuildFailedException("iOS Tracking Prompt: the message is empty. The app would be stopped by iOS when it asks.");
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            AppleTrackingAdapter adapter = Find();
            string root = report.summary.outputPath;

            string plistPath = Path.Combine(root, "Info.plist");
            if (adapter != null && File.Exists(plistPath))
            {
                var plist = new PlistDocument();
                plist.ReadFromFile(plistPath);
                plist.root.SetString("NSUserTrackingUsageDescription", adapter.Message.Trim());
                plist.WriteToFile(plistPath);
            }

            // The native file is always compiled, so the framework is always needed. Weak: it does not exist before iOS 14.
            string projectPath = PBXProject.GetPBXProjectPath(root);
            if (!File.Exists(projectPath)) return;
            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            project.AddFrameworkToProject(project.GetUnityFrameworkTargetGuid(), "AppTrackingTransparency.framework", true);
            project.WriteToFile(projectPath);
        }

        private static AppleTrackingAdapter Find()
        {
            string[] found = AssetDatabase.FindAssets("t:AppleTrackingAdapter");
            return found.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<AppleTrackingAdapter>(AssetDatabase.GUIDToAssetPath(found[0]));
        }
    }
}
#endif
