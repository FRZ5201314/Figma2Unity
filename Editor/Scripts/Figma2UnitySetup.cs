using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace FigmaUiImporter.Editor
{
    /// <summary>从已安装的包定位引导程序。只有用户明确操作后才部署本机工具或注册 CLI。</summary>
    internal static class Figma2UnitySetup
    {
        [Serializable]
        internal sealed class Result
        {
            public bool ok, installed;
            public string message, config, entry;
            public Service bridge;
            public Client[] unityClients;
        }

        [Serializable]
        internal sealed class Service
        {
            public string version;
            public int port, sessions;
        }

        [Serializable]
        internal sealed class Client
        {
            public bool connected;
            public string projectPath, projectName;
        }

        /// <summary>兼容 Git、嵌入式包和放到 Assets 下的源码。</summary>
        internal static string Script()
        {
            var package = PackageInfo.FindForAssembly(typeof(Figma2UnitySetup).Assembly);
            string root = package?.resolvedPath;
            if (string.IsNullOrEmpty(root))
            {
                foreach (string guid in AssetDatabase.FindAssets("Figma2UnitySetup t:MonoScript"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (path.EndsWith("/Editor/Scripts/Figma2UnitySetup.cs", StringComparison.Ordinal))
                        root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), "../.."));
                }
            }
            if (string.IsNullOrEmpty(root)) throw new FileNotFoundException("Cannot locate Figma2Unity package.");
            string script = Path.Combine(root, "Tools~/Figma2Unity.Mcp/src/setup.js");
            if (!File.Exists(script)) throw new FileNotFoundException("Missing Tools~/Figma2Unity.Mcp/src/setup.js in package.");
            return script;
        }

        internal static string NodePath()
        {
            string exe = Application.platform == RuntimePlatform.WindowsEditor ? "node.exe" : "node";
            string paths = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (Application.platform == RuntimePlatform.OSXEditor) paths += ":/opt/homebrew/bin:/usr/local/bin";
            if (Application.platform == RuntimePlatform.WindowsEditor)
                paths += ";" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs");
            foreach (string dir in paths.Split(Path.PathSeparator))
            {
                if (string.IsNullOrEmpty(dir) || !Path.IsPathRooted(dir)) continue;
                string file = Path.Combine(dir, exe);
                if (File.Exists(file)) return file;
            }
            throw new FileNotFoundException("Node.js 20+ required. Install Node and restart Unity Hub.");
        }

        /// <summary>主线程只做包路径查询，子进程和 npm 安装均在后台等待。</summary>
        internal static Task<string> Run(string action)
        {
            string script = Script();
            string node = NodePath();
            return Task.Run(() => Execute(node, script, action));
        }

        internal static string Execute(string node, string script, string action)
        {
            if (action != "check" && action != "start" && action != "stop" &&
                action != "config" && action != "codex" && action != "claude")
                throw new ArgumentException("Unknown setup command.");
            var info = new ProcessStartInfo(node, "\"" + script + "\" " + action)
            {
                WorkingDirectory = Path.GetDirectoryName(script),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["PATH"] = Path.GetDirectoryName(node) + Path.PathSeparator +
                Environment.GetEnvironmentVariable("PATH");
            using (var process = Process.Start(info))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(270000))
                {
                    process.Kill();
                    throw new TimeoutException("Setup timed out. Check Node.js and the npm registry.");
                }
                // CLI 配置可能含有私有内容，窗口只显示引导程序返回的结构化摘要。
                if (string.IsNullOrWhiteSpace(output.Result))
                    throw new InvalidOperationException("Setup failed. Check Node.js 20+, package files and permissions.");
                error.Wait();
                return output.Result;
            }
        }
    }
}
