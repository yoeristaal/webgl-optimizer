using System;
using System.Collections.Generic;
using System.Linq;
using CrazyGames.TreeLib;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace CrazyGames.WindowComponents.BuildProfileOptimizations
{
    class BuildProfileTree : TreeViewWithTreeModel<BuildProfileTreeItem>
    {
        public BuildProfileTree(TreeViewState<int> treeViewState, MultiColumnHeader multiColumnHeader, TreeModel<BuildProfileTreeItem> model)
            : base(treeViewState, multiColumnHeader, model)
        {
            showBorder = true;
            showAlternatingRowBackgrounds = true;
            multiColumnHeader.sortingChanged += OnSortingChanged;
            Reload();
        }

        void SortIfNeeded(TreeViewItem<int> root, IList<TreeViewItem<int>> rows)
        {
            if (rows.Count <= 1)
                return;

            if (multiColumnHeader.sortedColumnIndex == -1)
            {
                return;
            }

            var sortedColumns = multiColumnHeader.state.sortedColumns;

            if (sortedColumns.Length == 0)
                return;

            var items = rootItem.children.Cast<TreeViewItemData<BuildProfileTreeItem>>().OrderBy(i => i.data.ProfileName);
            var sortedColumnIndex = sortedColumns[0];
            var ascending = multiColumnHeader.IsSortedAscending(sortedColumnIndex);

            switch (sortedColumnIndex)
            {
                case 0:
                    items = items.Order(i => i.data.ProfileName, ascending);
                    break;
                case 1:
                    items = items.Order(i => i.data.PlatformName, ascending);
                    break;
                case 2:
                    items = items.Order(i => i.data.GameName, ascending);
                    break;
                case 3:
                    items = items.Order(i => i.data.FirstScene, ascending);
                    break;
                case 4:
                    items = items.Order(i => i.data.IsActive, ascending);
                    break;
                case 5:
                    items = items.Order(i => i.data.SceneCount, ascending);
                    break;
            }

            rootItem.children = items.Cast<TreeViewItem<int>>().ToList();
            TreeToList(root, rows);
            Repaint();
        }

        public static void TreeToList(TreeViewItem<int> root, IList<TreeViewItem<int>> result)
        {
            if (root == null)
                throw new NullReferenceException("root");
            if (result == null)
                throw new NullReferenceException("result");

            result.Clear();

            if (root.children == null)
                return;

            Stack<TreeViewItem<int>> stack = new Stack<TreeViewItem<int>>();
            for (int i = root.children.Count - 1; i >= 0; i--)
                stack.Push(root.children[i]);

            while (stack.Count > 0)
            {
                TreeViewItem<int> current = stack.Pop();
                result.Add(current);

                if (current.hasChildren && current.children[0] != null)
                {
                    for (int i = current.children.Count - 1; i >= 0; i--)
                    {
                        stack.Push(current.children[i]);
                    }
                }
            }
        }

        void OnSortingChanged(MultiColumnHeader multiColumnHeader)
        {
            SortIfNeeded(rootItem, GetRows());
        }

        protected override IList<TreeViewItem<int>> BuildRows(TreeViewItem<int> root)
        {
            var rows = base.BuildRows(root);
            SortIfNeeded(root, rows);
            return rows;
        }

        protected override void RowGUI(RowGUIArgs args)
        {
            var item = (TreeViewItemData<BuildProfileTreeItem>)args.item;

            for (int i = 0; i < args.GetNumVisibleColumns(); ++i)
            {
                CellGUI(args.GetCellRect(i), item, args.GetColumn(i), ref args);
            }
        }

        private void CellGUI(Rect cellRect, TreeViewItemData<BuildProfileTreeItem> item, int column, ref RowGUIArgs args)
        {
            CenterRectUsingSingleLineHeight(ref cellRect);

            switch (column)
            {
                case 0: // Profile Name
                    GUI.Label(cellRect, item.data.ProfileName);
                    break;
                case 1: // Platform
                    GUI.Label(cellRect, item.data.PlatformName);
                    break;
                case 2: // Game Name
                    GUI.Label(cellRect, item.data.GameName);
                    break;
                case 3: // First Scene
                    GUI.Label(cellRect, item.data.FirstScene);
                    break;
                case 4: // Active
                    GUI.Label(cellRect, item.data.IsActive ? "Yes" : "No");
                    break;
                case 5: // Scenes (count)
                    GUI.Label(cellRect, item.data.SceneCount.ToString());
                    break;
                case 6:
                    if (HeadlessProfileBuild.IsRunning && item.data.Profile != null
                        && HeadlessProfileBuild.RunningProfilePath == AssetDatabase.GetAssetPath(item.data.Profile))
                    {
                        using (new EditorGUI.DisabledScope(HeadlessProfileBuild.IsCancelling))
                        {
                            if (GUI.Button(cellRect, new GUIContent(HeadlessProfileBuild.IsCancelling ? "Cancelling..." : "Cancel build", "Stop the batch-mode Unity process and its child processes.")))
                                HeadlessProfileBuild.Cancel();
                        }
                        break;
                    }
                    using (new EditorGUI.DisabledScope(HeadlessProfileBuild.IsRunning || EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer))
                    {
                        if (GUI.Button(cellRect, new GUIContent(HeadlessProfileBuild.IsRunning ? "Build running..." : "Headless build", "Build this profile in a separate Unity batch-mode process without launching the player.")))
                            HeadlessProfileBuild.Start(item.data.Profile);
                    }
                    break;
            }
        }

        protected override void SelectionChanged(IList<int> selectedIds)
        {
            base.SelectionChanged(selectedIds);
            if (selectedIds == null || selectedIds.Count == 0)
                return;
            var item = treeModel.Find(selectedIds[0]);
            if (item == null)
                return;
            if (item?.Profile != null)
            {
                Selection.activeObject = item.Profile;
            }
        }
    }
}
