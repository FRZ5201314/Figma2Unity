using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>每个任务在 Library 留一份进度。恢复只使用调用者重新提交并通过预检的目标。</summary>
    internal sealed class FigmaImportJournal
    {
        [Serializable]
        internal sealed class Entry
        {
            public string input, disk, state;
        }

        [Serializable]
        internal sealed class Record
        {
            public int version;
            public string id, request;
            public Entry[] entries;
        }

        private readonly Record _current, _previous;
        private readonly string _file;

        private FigmaImportJournal(Record current, Record previous)
        {
            _current = current;
            _previous = previous;
            _file = FileFor(current.id);
        }

        internal static string FileFor(string id)
        {
            if (!Guid.TryParse(id, out var guid)) throw new InvalidOperationException("Invalid import job ID.");
            return FigmaPathUtility.ToFullPath("Library/Figma2Unity/Imports/" + guid.ToString("D") + ".json");
        }

        /// <summary>校验原请求，允许预检和执行共用记录。场景必须是同一个已保存的 Canvas。</summary>
        internal static FigmaImportJournal Open(Figma2UnityImportPayload payload, FigmaImportSettings settings, int count)
        {
            bool resume = !string.IsNullOrEmpty(payload.resumeJobId);
            if (payload.recoveryVersion == 0 && !resume) return null;
            if (payload.recoveryVersion != 1) throw new InvalidOperationException("Unsupported import journal.");
            if (payload.settings.dryRun && !resume) return null;

            var options = JsonUtility.FromJson<Figma2UnityImportSettings>(JsonUtility.ToJson(payload.settings));
            options.dryRun = false;
            // 允许用户另行确认脏场景，仍须通过入口处的实际场景检查。
            options.allowDirtyScene = false;
            string target = Application.dataPath;
            if (!settings.PrefabOnly)
            {
                var canvas = settings.TargetCanvas;
                if (resume && string.IsNullOrEmpty(canvas.gameObject.scene.path))
                    throw new InvalidOperationException("Cannot verify an unsaved scene for recovery.");
                target += "|" + canvas.gameObject.scene.path + "|" + UnityEditor.GlobalObjectId.GetGlobalObjectIdSlow(canvas);
            }
            var current = new Record
            {
                version = 1, id = Guid.Parse(payload.jobId).ToString("D"), entries = new Entry[count],
                request = FigmaSharedAssets.Key(target + "|" + JsonUtility.ToJson(options))
            };
            Record prior = null;
            if (resume)
            {
                try { prior = JsonUtility.FromJson<Record>(File.ReadAllText(FileFor(payload.resumeJobId))); }
                catch (Exception e) { throw new InvalidOperationException("Cannot read import checkpoint: " + e.Message); }
                if (prior == null || prior.version != 1 || prior.id != payload.resumeJobId || prior.request != current.request ||
                    prior.entries == null || prior.entries.Length != count || prior.entries.Any(e => e == null))
                    throw new InvalidOperationException("Checkpoint does not match this project, target, settings or batch.");
            }
            return new FigmaImportJournal(current, prior);
        }

        internal string Previous(int index) => _previous?.entries[index].state;

        internal static bool Completed(string state) => state == "imported" || state == "unchanged";

        // 记录页面独占的文件，公共库允许其他包追加。共享依赖由常规预检和同步基线校验。
        private static string Disk(Figma2UnityImportPackageResult item)
        {
            var text = new StringBuilder();
            void Append(string path)
            {
                text.Append(path).Append('|').Append(File.Exists(path) ? FigmaSharedAssets.Digest(path) : "-").Append('\n');
            }
            foreach (var file in new[] {item.manifestPath, item.outputFolder + "/sync.json",
                item.outputFolder + "/diagnostics.json", item.prefabPath})
            {
                if (string.IsNullOrEmpty(file)) continue;
                Append(file);
                Append(file + ".meta");
            }
            return FigmaSharedAssets.Key(text.ToString());
        }

        /// <summary>按原次序核对输入、落盘基线和目标。丢失回执时仅接受完整验证的结果或原状。</summary>
        internal void Check(int index, Figma2UnityImportPackageResult item)
        {
            var entry = new Entry
            {
                state = "pending", disk = Disk(item),
                input = FigmaSharedAssets.Key(JsonUtility.ToJson(new Input
                {
                    path = item.packagePath, hash = item.packageHash, source = item.inputHash,
                    manifest = item.manifestPath, prefab = item.prefabPath, shared = item.sharedFolder
                }))
            };
            _current.entries[index] = entry;
            if (_previous == null) return;
            Entry old = _previous.entries[index];
            if (old.input != entry.input) throw new InvalidDataException("Package, order, font or target changed since checkpoint.");
            bool done = Completed(old.state);
            bool unknown = old.state == "unconfirmed" || old.state == "failed";
            if (!done && !unknown && old.state != "pending" && old.state != "skipped" && old.state != "restored")
                throw new InvalidDataException("Unknown checkpoint state.");
            bool verified = item.syncStatus == "unchanged";
            if (done && !verified) throw new InvalidDataException("Completed output no longer matches. Refusing replay.");
            if (old.disk != entry.disk && !(unknown && verified && !item.localPrefabChanges))
                throw new InvalidDataException("Output changed or partial files remain. Inspect before retrying.");
            if (verified) entry.state = "unchanged";
        }

        [Serializable]
        private sealed class Input
        {
            public string path, hash, source, manifest, prefab, shared;
        }

        internal void Begin() => Write(true);

        internal void Mark(int index, string state, Figma2UnityImportPackageResult item = null)
        {
            var entry = _current.entries[index];
            if (item != null && Completed(state)) entry.disk = Disk(item);
            entry.state = state;
            Write(false);
        }

        // 先落盘再替换，进程中止最多留下上一条可读记录。首次写入禁止覆盖旧任务。
        private void Write(bool first)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(JsonUtility.ToJson(_current));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (first) File.Move(temp, _file);
                else File.Replace(temp, _file, null);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
