using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>Stops a release build that would ship with broken services. Development builds only get the messages.</summary>
    internal sealed class ServicesBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            bool development = (report.summary.options & BuildOptions.Development) != 0;
            var errors = new List<string>();
            foreach (GameServicesSettings settings in UsedSettings())
            {
                foreach (FoundProblem problem in ServicesProject.Check(settings))
                {
                    if (problem.Level == ProblemLevel.Info) continue;
                    bool isError = problem.Level == ProblemLevel.Error;
                    if (isError) errors.Add(problem.Message);
                    string text = $"[GameCore.Services] {settings.name}: {problem.Message}";
                    if (isError && !development) Debug.LogError(text, problem.Source);
                    else Debug.LogWarning(text, problem.Source);
                }
            }

            if (errors.Count > 0 && !development)
                throw new BuildFailedException($"Game Services has {errors.Count} problem(s). Fix them in GameCore > Services > Control Panel:\n- {string.Join("\n- ", errors)}");
        }

        // Unused assets, e.g. of a test scene, must not stop a build. When no scene refers to one it is loaded some other way: check all.
        private static List<GameServicesSettings> UsedSettings()
        {
            List<GameServicesSettings> all = ServicesProject.FindSettings();
            if (all.Count == 0) return all;

            string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled && !string.IsNullOrEmpty(s.path)).Select(s => s.path).ToArray();
            var dependencies = new HashSet<string>(AssetDatabase.GetDependencies(scenes, true));
            List<GameServicesSettings> used = all.Where(s =>
            {
                string path = AssetDatabase.GetAssetPath(s);
                return dependencies.Contains(path) || path.Contains("/Resources/");
            }).ToList();
            return used.Count > 0 ? used : all;
        }
    }
}
