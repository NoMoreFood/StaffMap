using System;
using System.Collections.Generic;
using System.Linq;

namespace DrawTree
{
    public class TreeNodeModel<T> where T : class
    {
        public double Width { get; set; }
        public double X { get; set; }
        public int Y { get; set; }
        public double Mod { get; set; }
        internal double? PairedLeafGap { get; set; }
        public List<TreeNodeModel<T>> Children { get; } = new List<TreeNodeModel<T>>();
        public T Item { get; }

        public TreeNodeModel(T item) { Item = item; }
    }

    public static class TreeHelpers<T> where T : class
    {
        public static void CalculateNodePositions(TreeNodeModel<T> rootNode, double spacing = 1)
        {
            CalculateInitialX(rootNode, null, 0, spacing);

            // Shift the whole tree if any row extends left of the canvas.
            var leftContour = new Dictionary<int, double>();
            GetContour(rootNode, 0, leftContour, right: false);
            CalculateFinalPositions(rootNode, Math.Max(0, -leftContour.Values.Min()));
        }

        private static void CalculateFinalPositions(TreeNodeModel<T> node, double modSum)
        {
            node.X += modSum;
            modSum += node.Mod;

            foreach (var child in node.Children)
                CalculateFinalPositions(child, modSum);
        }

        private static void CalculateInitialX(TreeNodeModel<T> node, TreeNodeModel<T> previousSibling, int depth,
            double spacing)
        {
            node.Y = depth;
            var siblingContour = new Dictionary<int, double>();
            for (int index = 0; index < node.Children.Count; index++)
            {
                var child = node.Children[index];

                // Place terminal siblings in reading order with their inner edges facing the parent's center.
                if (node.PairedLeafGap.HasValue)
                {
                    child.X = (child.Width + node.PairedLeafGap.Value) * (index % 2 == 0 ? -.5 : .5);
                    child.Y = depth + 1 + index / 2;
                    child.Mod = 0;
                    continue;
                }
                CalculateInitialX(child, index == 0 ? null : node.Children[index - 1], depth + 1, spacing);
                if (index > 0 && child.Children.Count > 0) CheckForConflicts(child, siblingContour, spacing);
                if (index + 1 < node.Children.Count) GetContour(child, 0, siblingContour, right: true);
            }

            // Center parents over their children and leave the requested gap between sibling edges.
            bool leaf = node.Children.Count == 0;
            double mid = leaf || node.PairedLeafGap.HasValue ? 0 : (node.Children[0].X + node.Children.Last().X) / 2;
            node.X = previousSibling == null ? mid :
                previousSibling.X + (previousSibling.Width + node.Width) / 2 + spacing;
            node.Mod = leaf ? 0 : node.X - mid;
        }

        private static void CheckForConflicts(TreeNodeModel<T> node, Dictionary<int, double> siblingContour,
            double spacing)
        {
            double shiftValue = 0;

            var nodeContour = new Dictionary<int, double>();
            GetContour(node, 0, nodeContour, right: false);

            // Compare against the combined edge once instead of revisiting every earlier sibling subtree.
            int maxLevel = Math.Min(siblingContour.Keys.Max(), nodeContour.Keys.Max());
            for (int level = node.Y + 1; level <= maxLevel; level++)
                shiftValue = Math.Max(shiftValue, siblingContour[level] + spacing - nodeContour[level]);
            if (shiftValue > 0)
            {
                node.X += shiftValue;
                node.Mod += shiftValue;
            }
        }

        private static void GetContour(TreeNodeModel<T> node, double modSum, Dictionary<int, double> values, bool right)
        {
            double x = node.X + modSum + (right ? node.Width : -node.Width) / 2;
            if (values.TryGetValue(node.Y, out double edge)) x = right ? Math.Max(edge, x) : Math.Min(edge, x);
            values[node.Y] = x;
            foreach (var child in node.Children) GetContour(child, modSum + node.Mod, values, right);

            // An unpaired left card still needs room for its connector to the center trunk.
            if (right && node.PairedLeafGap.HasValue && node.Children.Count % 2 != 0)
            {
                int lastRow = node.Children.Last().Y;
                values[lastRow] = Math.Max(values[lastRow], node.X + modSum);
            }
        }
    }
}
