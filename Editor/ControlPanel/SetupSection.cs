using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.Editor.Dashboard;
using UnityEditor;
using UnityEngine;

namespace GameCore.Services.Editor
{
    /// <summary>Which SDKs are installed, which adapter assets exist, and what is still wrong.</summary>
    internal sealed class SetupSection : IServicesSection
    {
        private Vector2 _scroll;
        private List<AdapterInfo> _adapters;

        public string Title => "Setup";

        public string Status(ServicesContext context)
        {
            int used = context.Settings.Adapters.Count(a => a != null);
            return $"{used} SDK adapter{(used == 1 ? "" : "s")} in use";
        }

        public void Draw(ServicesContext context)
        {
            _adapters ??= ServicesProject.GetAdapters();
            Action later = null;

            GameCoreEditorUI.BeginToolbar();
            if (GameCoreEditorUI.ToolbarButton("Add adapters for all installed SDKs", 0f, "Creates the missing assets next to the settings and lists them"))
                later = () => ServicesProject.AddAllInstalled(context.Settings);
            if (GameCoreEditorUI.ToolbarButton("Look for SDKs again"))
                later = SdkDefines.Refresh;
            GUILayout.FlexibleSpace();
            GameCoreEditorUI.EndToolbar();

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawProblems(context);
            GUILayout.Space(6f);
            DrawAdapters(context, ref later);
            GUILayout.Space(10f);
            EditorGUILayout.EndScrollView();

            if (later == null) return;
            // After the layout is finished: these create assets and may open a dialog.
            EditorApplication.delayCall += () =>
            {
                later();
                context.Reload = true;
                _adapters = null;
                GameCoreEditorUI.Repaint();
            };
        }

        private static void DrawProblems(ServicesContext context)
        {
            GUI.Label(GameCoreEditorUI.HeaderRow(), "Problems", GameCoreEditorUI.HeaderLabel);
            if (context.Problems.Count == 0)
            {
                Rect ok = GameCoreEditorUI.PlainRow(0);
                GUI.Label(ok, "Nothing to fix.", GameCoreEditorUI.RowLabelMuted);
                return;
            }
            for (int i = 0; i < context.Problems.Count; i++)
            {
                FoundProblem problem = context.Problems[i];
                var text = new GUIContent(problem.Message, problem.Message);
                float textWidth = Mathf.Max(80f, GameCoreEditorUI.PaneWidth - 100f);
                float height = Mathf.Max(GameCoreEditorUI.RowHeight, GameCoreEditorUI.WrapMini.CalcHeight(text, textWidth) + 6f);
                Rect row = GameCoreEditorUI.PlainRow(i, height);
                string icon = problem.Level == ProblemLevel.Error ? "console.erroricon.sml" : problem.Level == ProblemLevel.Warning ? "console.warnicon.sml" : "console.infoicon.sml";
                GUI.Label(GameCoreEditorUI.TakeLeft(ref row, 24f), GameCoreEditorUI.Icon(icon));
                Rect button = GameCoreEditorUI.TakeRight(ref row, 60f);
                if (GUI.Button(new Rect(button.x, button.y + (button.height - 18f) * 0.5f, 56f, 18f), "Select", EditorStyles.miniButton))
                {
                    Selection.activeObject = problem.Source;
                    EditorGUIUtility.PingObject(problem.Source);
                }
                GUI.Label(GameCoreEditorUI.Inset(row, 2f, 3f), text, GameCoreEditorUI.WrapMini);
            }
        }

        private void DrawAdapters(ServicesContext context, ref Action later)
        {
            Rect header = GameCoreEditorUI.HeaderRow();
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 130f), "", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 130f), "State", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeRight(ref header, 110f), "Used for", GameCoreEditorUI.HeaderLabel);
            GUI.Label(header, "SDK", GameCoreEditorUI.HeaderLabel);

            for (int i = 0; i < _adapters.Count; i++)
            {
                AdapterInfo info = _adapters[i];
                ServicesAdapter listed = info.Type == null ? null : context.Settings.Adapters.FirstOrDefault(a => a != null && a.GetType() == info.Type);
                Rect row = GameCoreEditorUI.PlainRow(i);
                Rect buttons = GameCoreEditorUI.Inset(GameCoreEditorUI.TakeRight(ref row, 130f), 2f, 2f);
                Rect state = GameCoreEditorUI.TakeRight(ref row, 130f);
                GUI.Label(GameCoreEditorUI.TakeRight(ref row, 110f), info.Purpose, GameCoreEditorUI.RowLabelMuted);
                GUI.Label(row, new GUIContent(info.Title, "Needs: " + info.Sdk), GameCoreEditorUI.RowLabel);

                if (info.Type == null)
                {
                    GameCoreEditorUI.Pill(state, "NOT INSTALLED", GameCoreEditorUI.Neutral);
                    GUI.Label(buttons, new GUIContent("Needs its SDK", info.Sdk), GameCoreEditorUI.RowLabelMuted);
                }
                else if (listed == null)
                {
                    GameCoreEditorUI.Pill(state, info.Optional ? "OPTIONAL" : "NOT USED", info.Optional ? GameCoreEditorUI.Neutral : GameCoreEditorUI.Warn);
                    if (GUI.Button(buttons, "Use it", EditorStyles.miniButton))
                    {
                        Type type = info.Type;
                        later = () => ServicesProject.AddAdapter(context.Settings, type);
                    }
                }
                else
                {
                    bool broken = context.Problems.Any(p => p.Source == listed && p.Level == ProblemLevel.Error);
                    GameCoreEditorUI.Pill(state, broken ? "HAS ERRORS" : "READY", broken ? GameCoreEditorUI.Bad : GameCoreEditorUI.Good);
                    if (GUI.Button(buttons, "Settings", EditorStyles.miniButton))
                    {
                        Selection.activeObject = listed;
                        EditorGUIUtility.PingObject(listed);
                    }
                }
            }
        }
    }
}
