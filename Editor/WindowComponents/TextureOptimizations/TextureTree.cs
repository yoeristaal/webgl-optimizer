using System;
using System.Collections.Generic;
using System.Linq;
using CrazyGames.TreeLib;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace CrazyGames.WindowComponents.TextureOptimizations
{
    class TextureTree : TreeViewWithTreeModel<TextureTreeItem>
    {
        public TextureTree(TreeViewState<int> treeViewState, MultiColumnHeader multiColumnHeader, TreeModel<TextureTreeItem> model)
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

            var items = rootItem.children.Cast<TreeViewItemData<TextureTreeItem>>().OrderBy(i => i.data.TextureName);
            var sortedColumnIndex = sortedColumns[0];
            var ascending = multiColumnHeader.IsSortedAscending(sortedColumnIndex);
            switch (sortedColumnIndex)
            {
                case 11:
                    items = items.Order(i => i.data.BuildSize, ascending);
                    break;
                case 0:
                    items = items.Order(i => i.data.TextureName, ascending);
                    break;
                case 1:
                    items = items.Order(i => i.data.TextureType, ascending);
                    break;
                case 2:
                    items = items.Order(i => i.data.TextureMaxSize, ascending);
                    break;
                case 3:
                    items = items.Order(i => i.data.TextureWidth, ascending);
                    break;
                case 4:
                    items = items.Order(i => i.data.TextureHeight, ascending);
                    break;
                case 5:
                    items = items.Order(i => i.data.TextureCompressionName, ascending);
                    break;
                case 6:
                    items = items.Order(i => i.data.HasCrunchCompression, ascending);
                    break;
                case 7:
                    items = items.Order(i => i.data.CrunchCompressionQuality, ascending);
                    break;
                case 8:
                    items = items.Order(i => i.data.OverrideStatus, ascending);
                    break;
                case 9:
                    items = items.Order(i => i.data.TextureFormat, ascending);
                    break;
                case 10:
                    items = items.Order(i => i.data.CompressedSize, ascending);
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
            var item = (TreeViewItemData<TextureTreeItem>)args.item;

            if (Event.current.type == EventType.Repaint && !string.IsNullOrEmpty(item.data.ReviewReason))
                EditorGUI.DrawRect(args.rowRect, new Color(1f, 0.55f, 0.1f, args.selected ? 0.08f : 0.14f));

            for (int i = 0; i < args.GetNumVisibleColumns(); ++i)
            {
                CellGUI(args.GetCellRect(i), item, args.GetColumn(i), ref args);
            }
        }

        private void CellGUI(Rect cellRect, TreeViewItemData<TextureTreeItem> item, int column, ref RowGUIArgs args)
        {
            CenterRectUsingSingleLineHeight(ref cellRect);
            switch (column)
            {
                case 11:
                    var buildSize = item.data.BuildSize;
                    GUI.Label(cellRect, new GUIContent(buildSize.HasValue ? EditorUtility.FormatBytes((long)buildSize.Value) : "N/A", BuildAssetReport.SizeTooltip));
                    break;
                case 0:
                    var reason = item.data.ReviewReason;
                    GUI.Label(cellRect, new GUIContent(item.data.TextureName,
                        string.IsNullOrEmpty(reason) ? item.data.TexturePath : item.data.TexturePath + "\nReview settings:\n" + reason));
                    break;
                case 1:
                    GUI.Label(cellRect, item.data.TextureType.ToString());
                    break;
                case 2:
                    GUI.Label(cellRect, item.data.TextureMaxSize.ToString());
                    break;
                case 3:
                    GUI.Label(cellRect, item.data.TextureWidth?.ToString() ?? "N/A");
                    break;
                case 4:
                    GUI.Label(cellRect, item.data.TextureHeight?.ToString() ?? "N/A");
                    break;
                case 5:
                    GUI.Label(cellRect, item.data.TextureCompressionName);
                    break;
                case 6:
                    GUI.Label(cellRect, item.data.HasCrunchCompression ? "yes" : "no");
                    break;
                case 7:
                    GUI.Label(cellRect, item.data.CrunchCompressionQuality.ToString());
                    break;
                case 8:
                    GUI.Label(cellRect, item.data.OverrideStatus);
                    break;
                case 9:
                    GUI.Label(cellRect, item.data.TextureFormat.ToString());
                    break;
                case 10:
                    var size = item.data.CompressedSize;
                    GUI.Label(cellRect, size.HasValue ? EditorUtility.FormatBytes(size.Value) : "N/A");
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
            Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(item.TexturePath);
        }
    }
}
