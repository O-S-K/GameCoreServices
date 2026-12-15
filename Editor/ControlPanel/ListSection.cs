using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>One page of the Control Panel. The host updates and applies the SerializedObject around Draw.</summary>
    internal interface IServicesSection
    {
        string Title { get; }
        void Draw(ServicesContext context);
        /// <summary>Text for the status bar.</summary>
        string Status(ServicesContext context);
    }

    internal sealed class ServicesContext
    {
        public GameServicesSettings Settings;
        public SerializedObject Serialized;
        public List<FoundProblem> Problems = new();
        /// <summary>Set after changing assets outside the SerializedObject.</summary>
        public bool Reload;
    }

    /// <summary>
    /// A table of items with an "Id": search, sortable columns, fields edited in place, and a detail pane. The detail pane draws
    /// every serialized field, so fields added to the data later show up by themselves.
    /// </summary>
    internal abstract class ListSection : IServicesSection
    {
        protected sealed class Column
        {
            public string Title;
            public float Width;
            public string Property;
        }

        private readonly SplitState _split = new(430f) { MinLeft = 300f, MinRight = 240f };
        private string _search = "";
        private int _sortColumn = -2; // -2 = list order, -1 = id
        private bool _ascending = true;
        private int _selected; // the first row, so the detail pane is never empty without a reason
        private Vector2 _listScroll;
        private Vector2 _detailScroll;
        private Action<SerializedProperty> _pending;

        public abstract string Title { get; }
        protected abstract string ListPath { get; }
        protected abstract string ItemName { get; }
        protected abstract string EmptyText { get; }
        protected abstract Column[] Columns { get; }
        protected abstract void InitNew(SerializedProperty item);
        protected abstract string IdProblem(IReadOnlyList<string> ids, int index, out ProblemLevel level);
        protected virtual IEnumerable<string> ItemProblems(ServicesContext context, int index) => Enumerable.Empty<string>();
        protected abstract string CodeSnippet(SerializedProperty item);

        public string Status(ServicesContext context)
        {
            int count = context.Serialized.FindProperty(ListPath).arraySize;
            return $"{count} {ItemName}{(count == 1 ? "" : "s")}";
        }

        public void Draw(ServicesContext context)
        {
            SerializedProperty list = context.Serialized.FindProperty(ListPath);
            // The number of rows may only change at the start of a layout.
            if (_pending != null && Event.current.type == EventType.Layout)
            {
                Action<SerializedProperty> change = _pending;
                _pending = null;
                change(list);
                GUI.FocusControl(null);
            }
            _selected = Mathf.Clamp(_selected, list.arraySize > 0 ? 0 : -1, list.arraySize - 1);

            DrawToolbar(list);
            string[] ids = Enumerable.Range(0, list.arraySize).Select(i => Id(list, i)).ToArray();
            GameCoreEditorUI.BeginSplit(_split, GameCoreEditorUI.PaneWidth);
            DrawTable(context, list, ids);
            GameCoreEditorUI.SplitDivider(_split);
            DrawDetail(context, list, ids);
            GameCoreEditorUI.EndSplit();

            if (_pending != null) GameCoreEditorUI.Repaint();
        }

        private void DrawToolbar(SerializedProperty list)
        {
            GameCoreEditorUI.BeginToolbar();
            if (GameCoreEditorUI.ToolbarButton("+ Add", 54f)) _pending = l => Insert(l, "new_" + ItemName);
            using (new EditorGUI.DisabledScope(_selected < 0))
            {
                if (GameCoreEditorUI.ToolbarButton("Duplicate", 70f)) _pending = Duplicate;
                if (GameCoreEditorUI.ToolbarButton("Delete", 54f)) _pending = Delete;
            }
            GUILayout.FlexibleSpace();
            _search = GameCoreEditorUI.SearchField(_search, 150f);
            GameCoreEditorUI.EndToolbar();
        }

        private void DrawTable(ServicesContext context, SerializedProperty list, string[] ids)
        {
            Column[] columns = Columns;
            Rect header = GameCoreEditorUI.HeaderRow();
            for (int c = columns.Length - 1; c >= 0; c--) Header(GameCoreEditorUI.TakeRight(ref header, columns[c].Width), columns[c].Title, c);
            Header(header, "Id", -1);

            if (list.arraySize == 0)
            {
                GameCoreEditorUI.EmptyStateFill(EmptyText);
                return;
            }

            Func<int, IComparable> key = _sortColumn == -2 ? null : i => SortKey(list.GetArrayElementAtIndex(i), _sortColumn < 0 ? "Id" : columns[_sortColumn].Property);
            List<int> rows = ServicesTable.Order(list.arraySize, i => ids[i], _search, key, _ascending);
            if (rows.Count == 0)
            {
                GameCoreEditorUI.EmptyStateFill("Nothing matches the search.");
                return;
            }

            _listScroll = EditorGUILayout.BeginScrollView(_listScroll);
            for (int n = 0; n < rows.Count; n++)
            {
                int index = rows[n];
                SerializedProperty item = list.GetArrayElementAtIndex(index);
                Rect row = GameCoreEditorUI.PlainRow(n);
                if (index == _selected && Event.current.type == EventType.Repaint) EditorGUI.DrawRect(row, GameCoreEditorUI.RowSelected);
                if (GameCoreEditorUI.RowContextClick(row)) OpenMenu(index, item);

                for (int c = columns.Length - 1; c >= 0; c--)
                {
                    Rect cell = GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref row, columns[c].Width), 2f, 2f);
                    EditorGUI.PropertyField(cell, item.FindPropertyRelative(columns[c].Property), GUIContent.none);
                }

                string problem = IdProblem(ids, index, out ProblemLevel level);
                if (problem == null && (problem = ItemProblems(context, index).FirstOrDefault()) != null) level = ProblemLevel.Error;
                if (problem != null)
                {
                    Rect icon = GameCoreEditorUI.TakeLeft(ref row, 20f);
                    GUI.Label(icon, GameCoreEditorUI.Icon(level == ProblemLevel.Error ? "console.erroricon.sml" : "console.warnicon.sml", problem));
                }
                // Only the id selects: the other cells are fields.
                if (GUI.Button(row, string.IsNullOrEmpty(ids[index]) ? "(empty)" : ids[index], GameCoreEditorUI.RowLabel))
                {
                    _selected = index;
                    GUI.FocusControl(null);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawDetail(ServicesContext context, SerializedProperty list, string[] ids)
        {
            if (_selected < 0 || _selected >= list.arraySize)
            {
                GameCoreEditorUI.EmptyStateFill($"Select a {ItemName} to see all of its fields.");
                return;
            }

            SerializedProperty item = list.GetArrayElementAtIndex(_selected);
            _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll);
            GUILayout.Space(6f);
            GUILayout.Label(string.IsNullOrEmpty(ids[_selected]) ? "(empty)" : ids[_selected], GameCoreEditorUI.Title);

            string problem = IdProblem(ids, _selected, out ProblemLevel level);
            if (problem != null) EditorGUILayout.HelpBox(char.ToUpperInvariant(problem[0]) + problem.Substring(1), level == ProblemLevel.Error ? MessageType.Error : MessageType.Warning);
            foreach (string message in ItemProblems(context, _selected)) EditorGUILayout.HelpBox(message, MessageType.Error);

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 130f;
            ServicesSections.DrawChildren(item);
            EditorGUIUtility.labelWidth = labelWidth;

            GUILayout.Space(8f);
            string code = CodeSnippet(item);
            GUILayout.Label("In code", EditorStyles.boldLabel);
            EditorGUILayout.SelectableLabel(code, GameCoreEditorUI.CodeArea, GUILayout.Height(18f * (code.Count(c => c == '\n') + 1) + 10f));
            if (GUILayout.Button("Copy", GUILayout.Width(80f))) EditorGUIUtility.systemCopyBuffer = code;
            GUILayout.Space(8f);
            EditorGUILayout.EndScrollView();
        }

        private void OpenMenu(int index, SerializedProperty item)
        {
            _selected = index;
            string id = item.FindPropertyRelative("Id").stringValue;
            string code = CodeSnippet(item);
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Copy Id"), false, () => EditorGUIUtility.systemCopyBuffer = id);
            menu.AddItem(new GUIContent("Copy Code"), false, () => EditorGUIUtility.systemCopyBuffer = code);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Duplicate"), false, () => Later(Duplicate));
            menu.AddItem(new GUIContent("Delete"), false, () => Later(Delete));
            menu.ShowAsContext();
        }

        private void Later(Action<SerializedProperty> change)
        {
            _pending = change;
            GameCoreEditorUI.Repaint();
        }

        private void Insert(SerializedProperty list, string wantedId)
        {
            string id = ServicesTable.UniqueId(Enumerable.Range(0, list.arraySize).Select(i => Id(list, i)), wantedId);
            list.arraySize++;
            _selected = list.arraySize - 1;
            SerializedProperty item = list.GetArrayElementAtIndex(_selected);
            InitNew(item);
            item.FindPropertyRelative("Id").stringValue = id;
            _search = "";
        }

        private void Duplicate(SerializedProperty list)
        {
            if (_selected < 0 || _selected >= list.arraySize) return;
            string id = ServicesTable.UniqueId(Enumerable.Range(0, list.arraySize).Select(i => Id(list, i)), Id(list, _selected));
            list.InsertArrayElementAtIndex(_selected); // copies the element
            _selected++;
            list.GetArrayElementAtIndex(_selected).FindPropertyRelative("Id").stringValue = id;
        }

        private void Delete(SerializedProperty list)
        {
            if (_selected < 0 || _selected >= list.arraySize) return;
            list.DeleteArrayElementAtIndex(_selected);
            _selected = Mathf.Min(_selected, list.arraySize - 1);
        }

        private void Header(Rect rect, string title, int column)
        {
            if (!GameCoreEditorUI.SortHeader(rect, title, _sortColumn == column, _ascending)) return;
            if (_sortColumn != column) { _sortColumn = column; _ascending = true; }
            else if (_ascending) _ascending = false;
            else _sortColumn = -2;
        }

        private static string Id(SerializedProperty list, int index) => list.GetArrayElementAtIndex(index).FindPropertyRelative("Id").stringValue;

        private static IComparable SortKey(SerializedProperty item, string name)
        {
            SerializedProperty p = item.FindPropertyRelative(name);
            return p.propertyType switch
            {
                SerializedPropertyType.String => p.stringValue,
                SerializedPropertyType.Boolean => p.boolValue,
                SerializedPropertyType.Float => p.floatValue,
                SerializedPropertyType.Enum => p.enumValueIndex,
                SerializedPropertyType.Integer => p.intValue,
                _ => 0
            };
        }
    }

    internal static class ServicesSections
    {
        public static void DrawChildren(SerializedProperty parent)
        {
            SerializedProperty child = parent.Copy();
            SerializedProperty end = parent.GetEndProperty();
            bool enter = true;
            while (child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end))
            {
                EditorGUILayout.PropertyField(child, true);
                enter = false;
            }
        }
    }
}
