using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>The Services page of the GameCore Hub, also available as its own window.</summary>
    public sealed class ServicesDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string PrefSection = "GameCore.Services.Section";
        private const string PrefSettings = "GameCore.Services.Settings";
        private const double CheckInterval = 2.0;

        private readonly IServicesSection[] _sections =
        {
            new SetupSection(), new PlacementsSection(), new ProductsSection(), new OffersSection(), new ExperimentsSection(), new RemoteConfigSection(),
            new RulesSection(), new LiveSection()
        };
        private readonly ServicesContext _context = new();
        private List<GameServicesSettings> _all = new();
        private int _section;
        private double _nextCheck;

        public string Id => "packages.services.panel";
        public string Title => "Services";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Production;
        public int Order => 40;

        public string BadgeText
        {
            get
            {
                int errors = _context.Problems.Count(p => p.Level == ProblemLevel.Error);
                return errors == 0 ? null : $"{errors} ERR";
            }
        }

        [MenuItem("GameCore/Services/Control Panel", false, 0)]
        private static void OpenWindow() => GameCoreToolWindow.Open<ServicesDashboardTab>("GameCore Services", new Vector2(780f, 480f));

        public void OnEnable()
        {
            _section = Mathf.Clamp(EditorPrefs.GetInt(PrefSection, 0), 0, _sections.Length - 1);
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.projectChanged += OnProjectChanged;
            Reload();
        }

        public void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.projectChanged -= OnProjectChanged;
        }

        // Settings created, renamed or deleted in the Project window.
        private void OnProjectChanged()
        {
            _context.Reload = true;
            GameCoreEditorUI.Repaint();
        }

        public void OnInspectorUpdate()
        {
            if (Application.isPlaying) GameCoreEditorUI.Repaint();
            else if (EditorApplication.timeSinceStartup >= _nextCheck)
            {
                Check();
                GameCoreEditorUI.Repaint();
            }
        }

        public void OnGUI()
        {
            // Only between two layouts, otherwise the number of controls changes in the middle of one.
            if (Event.current.type == EventType.Layout && (_context.Reload || _all.Any(s => s == null))) Reload();

            if (_context.Settings == null)
            {
                DrawNoSettings();
                return;
            }

            DrawHeader();
            _context.Serialized.UpdateIfRequiredOrScript();
            IServicesSection section = _sections[_section];
            EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
            section.Draw(_context);
            EditorGUILayout.EndVertical();
            if (_context.Serialized.ApplyModifiedProperties()) _nextCheck = 0;

            int errors = _context.Problems.Count(p => p.Level == ProblemLevel.Error), warnings = _context.Problems.Count(p => p.Level == ProblemLevel.Warning);
            GameCoreEditorUI.StatusBar(errors + warnings == 0 ? "No problems" : $"{Count(errors, "error")}, {Count(warnings, "warning")}  (see Setup)", section.Status(_context),
                errors > 0 ? MessageType.Error : warnings > 0 ? MessageType.Warning : MessageType.None);
        }

        private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

        private void DrawHeader()
        {
            GameCoreEditorUI.BeginToolbar();
            for (int i = 0; i < _sections.Length; i++)
            {
                if (!GameCoreEditorUI.ToolbarToggle(_section == i, _sections[i].Title) || _section == i) continue;
                _section = i;
                EditorPrefs.SetInt(PrefSection, i);
                GUI.FocusControl(null);
                GUIUtility.ExitGUI(); // the new section has other controls
            }
            GUILayout.FlexibleSpace();
            if (_all.Count > 1)
            {
                int current = _all.IndexOf(_context.Settings);
                int picked = EditorGUILayout.Popup(current, SettingsNames(), EditorStyles.toolbarPopup, GUILayout.MaxWidth(220f));
                if (picked != current)
                {
                    Use(_all[picked]);
                    GUIUtility.ExitGUI();
                }
            }
            if (GameCoreEditorUI.ToolbarButton("Select asset"))
            {
                Selection.activeObject = _context.Settings;
                EditorGUIUtility.PingObject(_context.Settings);
            }
            GameCoreEditorUI.EndToolbar();
        }

        // The file name is enough unless two assets share it.
        private string[] SettingsNames() => _all.Select(s => _all.Count(o => o.name == s.name) == 1 ? s.name : AssetDatabase.GetAssetPath(s).Replace('/', '∕')).ToArray();

        private void DrawNoSettings()
        {
            GUILayout.FlexibleSpace();
            GUILayout.Label("This project has no Game Services settings yet.\n\nThey hold the ad placements, products, remote config defaults and the list of SDKs in use.", GameCoreEditorUI.EmptyState);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Create settings and use the installed SDKs", GUILayout.Height(28f), GUILayout.Width(300f)))
                EditorApplication.delayCall += () =>
                {
                    GameServicesSettings settings = ServicesProject.CreateSettings();
                    ServicesProject.AddAllInstalled(settings);
                    Selection.activeObject = settings;
                    _context.Reload = true;
                    GameCoreEditorUI.Repaint();
                };
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            GUILayout.Label($"Saved in {ServicesProject.DefaultFolder}", GameCoreEditorUI.EmptyState);
            GUILayout.FlexibleSpace();
        }

        private void Reload()
        {
            _context.Reload = false;
            _all = ServicesProject.FindSettings();
            string guid = EditorPrefs.GetString(PrefSettings + Application.dataPath, "");
            GameServicesSettings keep = _context.Settings != null && _all.Contains(_context.Settings)
                ? _context.Settings
                : _all.FirstOrDefault(s => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(s)) == guid) ?? _all.FirstOrDefault();
            Use(keep);
        }

        private void Use(GameServicesSettings settings)
        {
            _context.Settings = settings;
            _context.Serialized = settings == null ? null : new SerializedObject(settings);
            if (settings != null)
                EditorPrefs.SetString(PrefSettings + Application.dataPath, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)));
            Check();
        }

        private void Check()
        {
            _nextCheck = EditorApplication.timeSinceStartup + CheckInterval;
            if (_context.Settings == null)
            {
                _context.Problems.Clear();
                return;
            }
            try { _context.Problems = ServicesProject.Check(_context.Settings); }
            catch (Exception ex) { Debug.LogException(ex); }
        }

        private void OnUndo()
        {
            _nextCheck = 0;
            GameCoreEditorUI.Repaint();
        }
    }
}
