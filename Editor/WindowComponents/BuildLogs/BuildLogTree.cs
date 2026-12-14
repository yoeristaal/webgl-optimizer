using System;
using System.Collections.Generic;
using System.Linq;
using CrazyGames.TreeLib;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace CrazyOptimizer.Editor.WindowComponents.BuildLogs
{
    class BuildLogTree : TreeViewWithTreeModel<BuildLogTreeItem>
    {
        public BuildLogTree(TreeViewState<int> treeViewState, MultiColumnHeader multiColumnHeader, TreeModel<BuildLogTreeItem> model)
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
                return; // No column to sort for (just use the order the data are in)
            }

            var sortedColumns = multiColumnHeader.state.sortedColumns;

            if (sortedColumns.Length == 0)
                return;

            var items = rootItem.children.Cast<TreeViewItemData<BuildLogTreeItem>>().OrderBy(i => i.data.size);
            var sortedColumnIndex = sortedColumns[0];
            var ascending = multiColumnHeader.IsSortedAscending(sortedColumnIndex);
            switch (sortedColumnIndex)
            {
                case 0:
                    items = items.Order(i => i.data.sizeInBytes, ascending);
                    break;
                case 1:
                    items = items.Order(i => i.data.sizePercentage, ascending);
                    break;
                case 2:
                    items = items.Order(i => i.data.unoptimizedIssues.Count, ascending).ThenByDescending(i => i.data.sizeInBytes);
                    break;
                case 3:
                    items = items.Order(i => i.data.filePath, ascending);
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
            var item = (TreeViewItemData<BuildLogTreeItem>)args.item;

            for (int i = 0; i < args.GetNumVisibleColumns(); ++i)
            {
                CellGUI(args.GetCellRect(i), item, args.GetColumn(i), ref args);
            }
        }

        private void CellGUI(Rect cellRect, TreeViewItemData<BuildLogTreeItem> item, int column, ref RowGUIArgs args)
        {
            CenterRectUsingSingleLineHeight(ref cellRect);
            switch (column)
            {
                case 0:
                    GUI.Label(cellRect, $"{item.data.size} {item.data.sizeUnit}");
                    break;
                case 1:
                    GUI.Label(cellRect, $"{item.data.sizePercentage:0.##}%");
                    break;
                case 2:
                    if (item.data.IsUnoptimized)
                    {
                        var issues = item.data.unoptimizedIssues;
                        string labels = string.Join(", ", issues.Select(i => CrazyGames.Reporting.SizeAnalysis.UnoptimizedLabel(i.code)));
                        string tooltip = string.Join("\n\n", issues.Select(i => i.reason + "\nFix: " + i.recommendation));
                        var content = new GUIContent(labels, EditorGUIUtility.IconContent("console.warnicon.sml").image, tooltip);
                        GUI.Label(cellRect, content);
                    }
                    break;
                case 3:
                    GUI.Label(cellRect, item.data.IsUnoptimized
                        ? new GUIContent(item.data.filePath, string.Join("\n", item.data.unoptimizedIssues.Select(i => i.reason)))
                        : new GUIContent(item.data.filePath));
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
            Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(item.filePath);
        }
    }
}