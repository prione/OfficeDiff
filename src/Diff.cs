using System;
using System.Collections.Generic;
using System.Text;

namespace OfficeDiff
{
    internal sealed class Item
    {
        public readonly string Location, Value, ImagePath;
        public readonly bool Formula;

        public Item(string location, string value, string imagePath = null, bool formula = false)
        {
            Location = location;
            Value = value;
            ImagePath = imagePath;
            Formula = formula;
        }

        public string Key(bool ignore)
        {
            return ignore && ImagePath == null ? Diff.WithoutSpaces(Value, Formula) : Value;
        }
    }

    internal sealed class Section
    {
        public readonly string Name;
        public string SlideId;
        public readonly List<Item> Text = new List<Item>();
        public readonly List<Item> Images = new List<Item>();
        public readonly List<Item> Shapes = new List<Item>();

        public Section(string name) { Name = name; }
    }

    internal sealed class Document
    {
        public readonly string Path, Kind;
        public readonly List<Section> Parts = new List<Section>();
        public readonly List<string> Warnings = new List<string>();
        public Document(string path, string kind) { Path = path; Kind = kind; }

        public Section Add(string name)
        {
            var part = new Section(name);
            Parts.Add(part);
            return part;
        }
    }

    internal sealed class Change
    {
        public readonly Item Before, After;
        public readonly string Section;
        public Change(string section, Item before, Item after)
        {
            Section = section;
            Before = before;
            After = after;
        }
        public bool IsImage { get { return (Before ?? After).ImagePath != null; } }
        public string Action { get { return Before == null ? "追加" : After == null ? "削除" : "変更"; } }
        public string Title { get { return Section + "  /  " + (After ?? Before).Location; } }
    }

    internal static class Diff
    {
        // Avoid allocating new strings for ordinary numbers and short cell values.
        public static string WithoutSpaces(string s, bool formula = false)
        {
            StringBuilder b = null;
            bool quoted = false, sheet = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (formula && !sheet && c == '"') quoted = !quoted;
                if (formula && !quoted && c == '\'') sheet = !sheet;
                if (!quoted && !sheet && (char.IsWhiteSpace(c) || c == '\u200b'))
                {
                    if (b == null) b = new StringBuilder(s, 0, i, s.Length);
                }
                else if (b != null) b.Append(c);
            }
            return b == null ? s : b.ToString();
        }

        public static List<Change> Compare(Document left, Document right, bool ignore)
        {
            if (left.Kind != right.Kind)
                throw new InvalidOperationException("同じ種類の Office ファイルを選んでください。");
            var changes = new List<Change>();
            var used = new HashSet<Section>();
            // When PowerPoint inserts or removes slides it retains the other
            // slides' IDs, even though all following page numbers have changed.
            bool slideIds = left.Kind == "PowerPoint" && left.Parts.Count != right.Parts.Count &&
                left.Parts.TrueForAll(p => p.SlideId != null) && right.Parts.TrueForAll(p => p.SlideId != null);
            var byName = new Dictionary<string, Section>();
            foreach (var part in left.Parts) byName.Add(slideIds ? part.SlideId : part.Name, part);
            foreach (var part in right.Parts)
            {
                Section old;
                if (!byName.TryGetValue(slideIds ? part.SlideId : part.Name, out old) && ignore && left.Kind == "Excel")
                {
                    // Prefer the exact name when sheets differ only by spaces.
                    old = left.Parts.Find(x => !used.Contains(x) &&
                        !right.Parts.Exists(y => y.Name == x.Name) &&
                        WithoutSpaces(x.Name) == WithoutSpaces(part.Name));
                }
                if (old != null) used.Add(old);
                ComparePart(old ?? new Section(part.Name), part, right.Kind, changes, ignore);
            }
            foreach (var part in left.Parts)
                if (!used.Contains(part)) ComparePart(part, new Section(part.Name), left.Kind, changes, ignore);
            return changes;
        }

        static void ComparePart(Section a, Section b, string kind, List<Change> output, bool ignore)
        {
            if (kind == "Excel")
            {
                // A normal sheet is already in row/column order. Compare the aligned
                // prefix directly without building a hash table for every cell.
                int i = 0;
                while (i < a.Text.Count && i < b.Text.Count && a.Text[i].Location == b.Text[i].Location)
                {
                    CheckCell(a.Text[i], b.Text[i], b.Name, output, ignore);
                    i++;
                }
                var cells = new Dictionary<string, Item>(a.Text.Count-i, StringComparer.OrdinalIgnoreCase);
                for (int j = i; j < a.Text.Count; j++) cells.Add(a.Text[j].Location, a.Text[j]);
                for (int j = i; j < b.Text.Count; j++)
                {
                    var item = b.Text[j];
                    Item prev;
                    cells.TryGetValue(item.Location, out prev);
                    if (prev != null) cells.Remove(item.Location);
                    CheckCell(prev, item, b.Name, output, ignore);
                }
                if (cells.Count > 0)
                    for (int j = i; j < a.Text.Count; j++)
                    {
                        var item = a.Text[j];
                        if (cells.ContainsKey(item.Location) && item.Key(ignore).Length > 0)
                            output.Add(new Change(b.Name, item, null));
                    }
            }
            else Sequence(a.Text, b.Text, b.Name, output, ignore);
            Sequence(a.Shapes, b.Shapes, b.Name, output, ignore);
            Sequence(a.Images, b.Images, b.Name, output, false);
        }

        static void CheckCell(Item before, Item after, string sheet, List<Change> output, bool ignore)
        {
            if (before != null && before.Formula == after.Formula && before.Value == after.Value) return;
            if ((before == null ? "" : before.Key(ignore)) != after.Key(ignore) ||
                (before != null && before.Formula != after.Formula))
                output.Add(new Change(sheet, before, after));
        }

        static List<Item> Filter(List<Item> items, bool ignore)
        {
            if (!ignore) return items;
            return items.FindAll(item => item.Key(true).Length > 0);
        }

        // Align paragraphs and pictures by a longest increasing subsequence of
        // matching occurrences. Trim equal ends first, including repeated lines.
        static void Sequence(List<Item> old, List<Item> current, string name, List<Change> output, bool ignore)
        {
            var a = Filter(old, ignore);
            var b = Filter(current, ignore);
            int start = 0, endA = a.Count, endB = b.Count;
            while (start < endA && start < endB && a[start].Key(ignore) == b[start].Key(ignore)) start++;
            while (endA > start && endB > start && a[endA-1].Key(ignore) == b[endB-1].Key(ignore))
            { endA--; endB--; }
            if (start == endA && start == endB) return;
            var positions = new Dictionary<string, Queue<int>>();
            for (int j = start; j < endB; j++)
            {
                string key = b[j].Key(ignore);
                Queue<int> q;
                if (!positions.TryGetValue(key, out q)) positions.Add(key, q = new Queue<int>());
                q.Enqueue(j);
            }
            var match = new int[endA];
            var previous = new int[endA];
            var tails = new List<int>();
            for (int i = start; i < endA; i++)
            {
                Queue<int> q;
                if (!positions.TryGetValue(a[i].Key(ignore), out q) || q.Count == 0) continue;
                match[i] = q.Dequeue();
                int low = 0, high = tails.Count;
                while (low < high)
                {
                    int mid = (low + high) / 2;
                    if (match[tails[mid]] < match[i]) low = mid + 1;
                    else high = mid;
                }
                previous[i] = low == 0 ? -1 : tails[low-1];
                if (low == tails.Count) tails.Add(i);
                else tails[low] = i;
            }
            var anchors = new Stack<int>();
            anchors.Push(endA);
            if (tails.Count != 0)
                for (int i = tails[tails.Count-1]; i >= 0; i = previous[i]) anchors.Push(i);
            int x = start, y = start;
            foreach (int i in anchors)
            {
                int j = i == endA ? endB : match[i];
                while (x < i || y < j)
                    output.Add(new Change(name, x < i ? a[x++] : null, y < j ? b[y++] : null));
                x++; y++;
            }
        }
    }
}
