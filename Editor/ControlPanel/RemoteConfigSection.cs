using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>Default values while editing; the values in use, with their source and test overrides, while playing.</summary>
    internal sealed class RemoteConfigSection : IServicesSection
    {
        private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);
        private string _search = "";
        private string _newKey = "";
        private Vector2 _scroll;

        public string Title => "Remote Config";

        public string Status(ServicesContext context) => Application.isPlaying
            ? "Overrides last until Play Mode ends"
            : $"{context.Serialized.FindProperty("RemoteConfigDefaults").arraySize} default(s)";

        public void Draw(ServicesContext context)
        {
            if (Application.isPlaying && Core.IsReady && Core.TryGet(out IRemoteConfigService remote)) DrawLive(remote);
            else DrawDefaults(context.Serialized.FindProperty("RemoteConfigDefaults"));
        }

        private void DrawDefaults(SerializedProperty list)
        {
            int delete = -1;
            GameCoreEditorUI.BeginToolbar();
            if (GameCoreEditorUI.ToolbarButton("+ Add", 54f)) Add(list, "");
            if (GameCoreEditorUI.ToolbarButton("+ Known key", 84f, "Keys the services read themselves")) OpenKnownKeys(list);
            GUILayout.FlexibleSpace();
            _search = GameCoreEditorUI.SearchField(_search, 150f);
            GameCoreEditorUI.EndToolbar();

            Rect header = GameCoreEditorUI.HeaderRow();
            float keyWidth = GameCoreEditorUI.PaneWidth * 0.5f;
            GUI.Label(GameCoreEditorUI.TakeLeft(ref header, keyWidth), "Key", GameCoreEditorUI.HeaderLabel);
            GUI.Label(header, "Default value", GameCoreEditorUI.HeaderLabel);

            if (list.arraySize == 0)
            {
                GameCoreEditorUI.EmptyStateFill("No defaults yet.\n\nThese values are used when the game is offline and nothing was fetched before. Press Play to see the values in use.");
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            for (int i = 0, n = 0; i < list.arraySize; i++)
            {
                SerializedProperty item = list.GetArrayElementAtIndex(i);
                SerializedProperty key = item.FindPropertyRelative("Key"), value = item.FindPropertyRelative("Value");
                if (!GameCoreEditorUI.Matches(key.stringValue + " " + value.stringValue, _search)) continue;
                Rect row = GameCoreEditorUI.PlainRow(n++);
                if (GUI.Button(GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref row, 26f), 2f, 2f), "×", EditorStyles.miniButton)) delete = i;
                EditorGUI.PropertyField(GameCoreEditorUI.Inset(GameCoreEditorUI.TakeLeft(ref row, keyWidth), 2f, 2f), key, GUIContent.none);
                EditorGUI.PropertyField(GameCoreEditorUI.Inset(row, 2f, 2f), value, GUIContent.none);
            }
            EditorGUILayout.EndScrollView();

            if (delete < 0) return;
            list.DeleteArrayElementAtIndex(delete);
            GUI.FocusControl(null);
        }

        private void OpenKnownKeys(SerializedProperty list)
        {
            UnityEngine.Object target = list.serializedObject.targetObject;
            var used = new HashSet<string>(Enumerable.Range(0, list.arraySize).Select(i => list.GetArrayElementAtIndex(i).FindPropertyRelative("Key").stringValue));
            var menu = new GenericMenu();
            foreach (FieldInfo field in typeof(RemoteKeys).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)))
            {
                string key = (string)field.GetRawConstantValue();
                if (used.Contains(key)) menu.AddDisabledItem(new GUIContent(key), true);
                else menu.AddItem(new GUIContent(key), false, () =>
                {
                    // The menu answers later, when the drawn SerializedObject may be stale.
                    var serialized = new SerializedObject(target);
                    Add(serialized.FindProperty("RemoteConfigDefaults"), key);
                    serialized.ApplyModifiedProperties();
                });
            }
            menu.ShowAsContext();
        }

        private static void Add(SerializedProperty list, string key)
        {
            list.arraySize++;
            SerializedProperty item = list.GetArrayElementAtIndex(list.arraySize - 1);
            item.FindPropertyRelative("Key").stringValue = key;
            item.FindPropertyRelative("Value").stringValue = "";
        }

        private void DrawLive(IRemoteConfigService remote)
        {
            GameCoreEditorUI.BeginToolbar();
            GUILayout.Label("New override:", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            _newKey = GUILayout.TextField(_newKey, EditorStyles.toolbarTextField, GUILayout.Width(170f));
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_newKey)))
                if (GameCoreEditorUI.ToolbarButton("Add"))
                {
                    remote.SetOverride(_newKey.Trim(), "");
                    _newKey = "";
                    GUI.FocusControl(null);
                }
            GUILayout.FlexibleSpace();
            _search = GameCoreEditorUI.SearchField(_search, 150f);
            GameCoreEditorUI.EndToolbar();

            Rect header = GameCoreEditorUI.HeaderRow();
            float keyWidth = GameCoreEditorUI.PaneWidth * 0.36f;
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 260f), "Override", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 80f), "Source", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeLeft(ref header, keyWidth), "Key", GameCoreEditorUI.HeaderLabel);
            GUI.Label(header, "Value", GameCoreEditorUI.HeaderLabel);

            var values = remote.GetAll();
            if (values.Count == 0)
            {
                GameCoreEditorUI.EmptyStateFill("No values: nothing was fetched and there are no defaults.");
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            int n = 0;
            foreach (var (key, value, source) in values)
            {
                if (!GameCoreEditorUI.Matches(key + " " + value, _search)) continue;
                Rect row = GameCoreEditorUI.PlainRow(n++);
                Rect edit = GameCoreEditorUI.TakeRight(ref row, 260f);
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref row, 80f), source.ToString().ToUpperInvariant(), SourceColor(source));
                GUI.Label(GameCoreEditorUI.TakeLeft(ref row, keyWidth), new GUIContent(key, key), GameCoreEditorUI.RowLabel);
                GUI.Label(row, new GUIContent(value, value), GameCoreEditorUI.RowLabelMuted);

                using (new EditorGUI.DisabledScope(source != RemoteConfigSource.Override))
                    if (GUI.Button(GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref edit, 54f), 2f, 2f), "Clear", EditorStyles.miniButton))
                    {
                        remote.SetOverride(key, null);
                        _drafts.Remove(key);
                        GUI.FocusControl(null);
                    }
                if (!_drafts.TryGetValue(key, out string draft)) draft = value;
                Rect set = GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref edit, 44f), 2f, 2f);
                _drafts[key] = draft = EditorGUI.TextField(GameCoreEditorUI.Inset(edit, 2f, 2f), draft ?? "");
                if (draft == value) _drafts.Remove(key);
                using (new EditorGUI.DisabledScope(draft == value))
                    if (GUI.Button(set, "Set", EditorStyles.miniButton))
                    {
                        remote.SetOverride(key, draft);
                        _drafts.Remove(key);
                        GUI.FocusControl(null);
                    }
            }
            EditorGUILayout.EndScrollView();
        }

        private static Color SourceColor(RemoteConfigSource source) => source switch
        {
            RemoteConfigSource.Override => GameCoreEditorUI.Warn,
            RemoteConfigSource.Remote => GameCoreEditorUI.Good,
            RemoteConfigSource.Cached => GameCoreEditorUI.Accent,
            _ => GameCoreEditorUI.Neutral
        };
    }
}
