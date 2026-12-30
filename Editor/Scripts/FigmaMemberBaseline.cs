using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>记录生成节点本身的完整序列化摘要，避免同页的业务改动掩盖待删除对象上的手改。</summary>
    internal static class FigmaMemberBaseline
    {
        internal static List<FigmaSyncEntry> Capture(string path, FigmaLayerSnapshot tree, HashSet<string> eligible)
        {
            var result = new List<FigmaSyncEntry>();
            var owners = new Dictionary<long, string>();
            var counts = new Dictionary<string, int>();
            var blocks = new Dictionary<string, List<string>>();
            foreach (var pair in tree.Members)
            {
                if (eligible != null && !eligible.Contains(pair.Key)) continue;
                var t = pair.Value;
                if (PrefabUtility.IsPartOfPrefabInstance(t)) continue;
                var objects = t.GetComponents<UnityEngine.Component>().Cast<Object>().Concat(new Object[] { t.gameObject }).ToArray();
                counts[pair.Key] = objects.Length;
                blocks[pair.Key] = new List<string>();
                foreach (var obj in objects)
                    if (obj && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id))
                        owners.Add(id, pair.Key);
            }
            if (owners.Count == 0) return result;
            // 只保存摘要。二进制或无法逐项核对的节点不授予“手改页面中可删除”的资格。
            using (var reader = File.OpenText(path))
            {
                if (reader.Peek() != '%' || reader.ReadLine() != "%YAML 1.1") return result;
                var text = new StringBuilder();
                string current = null, line;
                void Flush()
                {
                    if (current != null) blocks[current].Add(FigmaSharedAssets.Key(text.ToString()));
                    text.Clear();
                }
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("--- !u!", StringComparison.Ordinal))
                    {
                        Flush();
                        current = null;
                        int start = line.IndexOf('&') + 1;
                        if (start > 0 && long.TryParse(line.Substring(start), out var id))
                            owners.TryGetValue(id, out current);
                    }
                    if (current != null) text.Append(line).Append('\n');
                }
                Flush();
            }
            foreach (var pair in blocks)
                if (counts[pair.Key] == pair.Value.Count)
                    result.Add(new FigmaSyncEntry(pair.Key, FigmaSharedAssets.Key(string.Join("|", pair.Value.OrderBy(x => x, StringComparer.Ordinal)))));
            return result;
        }

        internal static HashSet<string> Unmodified(string path, FigmaLayerSnapshot local, FigmaSyncRecord previous)
        {
            if (previous.memberHashes == null || previous.memberHashes.Count == 0) return new HashSet<string>();
            var known = previous.memberHashes.ToDictionary(e => e.id, e => e.hash);
            return new HashSet<string>(Capture(path, local, null)
                .Where(e => known.TryGetValue(e.id, out var hash) && hash == e.hash).Select(e => e.id));
        }
    }
}
