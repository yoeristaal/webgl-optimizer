using CrazyGames.WindowComponents;
using CrazyGames.WindowComponents.ModelOptimizations;
using CrazyGames.WindowComponents.MaterialOptimizations;
using CrazyGames.WindowComponents.TextureOptimizations;
using CrazyGames.WindowComponents.BuildProfileOptimizations;
using CrazyOptimizer.Editor.WindowComponents.BuildLogs;
using System;
using CrazyGames.WindowComponents.AudioOptimizations;
using UnityEditor;
using UnityEngine;

namespace CrazyGames
{
    public class OptimizerWindow : EditorWindow
    {
        private int _toolbarInt = 0;
        private Vector2 _scrollPosition;
        private readonly string[] _toolbarStrings = { "Export", "Textures", "Models", "Materials", "Build Profiles", "Audio clips", "Build logs", "About" };
        public static EditorWindow EditorWindowInstance;

        [MenuItem("Tools/WebGL Optimizer/Open analysis window")]
        public static void ShowWindow()
        {
            EditorWindowInstance = GetWindow(typeof(OptimizerWindow), false, "WebGL Optimizer");
            EditorWindowInstance.minSize = new Vector2(800, 600);
        }

        private void OnEnable()
        {
            EditorWindowInstance = this;
        }

        void OnGUI()
        {
            _toolbarInt = GUILayout.Toolbar(_toolbarInt, _toolbarStrings);
            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);
            EditorGUILayout.BeginVertical(EditorStyles.inspectorDefaultMargins);

            switch (_toolbarInt)
            {
                case 0:
                    ExportOptimizations.RenderGUI();
                    break;
                case 1:
                    TextureOptimization.RenderGUI();
                    break;
                case 2:
                    ModelOptimization.RenderGUI();
                    break;
                case 3:
                    MaterialOptimization.RenderGUI();
                    break;
                case 4:
                    BuildProfileOptimization.RenderGUI();
                    break;
                case 5:
                    AudioOptimization.RenderGUI();
                    break;
                case 6:
                    BuildLogs.RenderGUI();
                    break;
                case 7:
                    About.RenderGUI();
                    break;
            }

            GUILayout.Space(50);
            RenderCredits();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
        }

        void RenderCredits()
        {
            // don't render the about section when the package is integrated in CrazySDK
            if (Type.GetType("CrazyGames.SiteLock") != null)
                return;

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            var banner = Resources.Load<Texture>("CrazyGamesLogo");
            GUILayout.Box(banner, GUILayout.Height(45));

            EditorGUILayout.BeginVertical();
            GUILayout.Label("Maintained by volunteers and CrazyGames.", EditorStyles.miniLabel);
            GUILayout.Label("We can make your game popular on the Web!", EditorStyles.miniLabel);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("GitHub"))
                Application.OpenURL("https://github.com/CrazyGamesCom/unity-optimizations-package");
            GUILayout.Label("|");
            if (GUILayout.Button("Submit game on CrazyGames"))
                Application.OpenURL("https://developer.crazygames.com/");
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void OnDestroy()
        {
            TextureOptimization.CancelAnalysis();
            ModelOptimization.CancelAnalysis();
            MaterialOptimization.CancelAnalysis();
            AudioOptimization.CancelAnalysis();
            BuildProfileOptimization.CancelAnalysis();
            BuildLogs.CancelAnalysis();
            RecommendationPanel.CancelChanges();
            EditorWindowInstance = null;
        }
    }
}
