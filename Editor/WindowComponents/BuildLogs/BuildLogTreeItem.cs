using System;
using System.IO;
using CrazyGames.TreeLib;
using UnityEditor;

namespace CrazyOptimizer.Editor.WindowComponents.BuildLogs
{
    public class BuildLogTreeItem : TreeElement
    {
        public readonly float size;
        public readonly string sizeUnit;
        public float sizePercentage { get; internal set; }
        public readonly string filePath;
        /// <summary>Size findings from SizeAnalysis.UnoptimizedIssues for the current importer settings; empty when optimized or not checked.</summary>
        internal System.Collections.Generic.List<CrazyGames.Reporting.SizeFinding> unoptimizedIssues = new System.Collections.Generic.List<CrazyGames.Reporting.SizeFinding>();
        internal bool IsUnoptimized => unoptimizedIssues.Count > 0;

        public double sizeInBytes
        {
            get
            {
                switch (sizeUnit)
                {
                    case "b":
                        return size;
                    case "kb":
                        return (double)size * 1024;
                    case "mb":
                        return (double)size * 1024 * 1024;
                    case "gb":
                        return (double)size * 1024 * 1024 * 1024;
                    default:
                        throw new Exception("Unknown size unit " + sizeUnit);
                }
            }
        }


        public BuildLogTreeItem(string name, int depth, int id, float size, string sizeUnit, float sizePercentage, string filePath) : base(name, depth, id)
        {
            if (depth == -1)
                return;
            this.size = size;
            this.sizeUnit = sizeUnit;
            this.sizePercentage = sizePercentage;
            this.filePath = filePath;
        }
    }
}