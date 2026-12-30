using UnityEditor;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    /// <summary>导入器和连接中心共用的主题、标题栏与操作按钮。</summary>
    internal static class FigmaWorkspaceGui
    {
        internal static Color Canvas => EditorGUIUtility.isProSkin ? new Color32(37, 40, 44, 255) : new Color32(220, 225, 229, 255);
        internal static Color Surface => EditorGUIUtility.isProSkin ? new Color32(50, 54, 59, 255) : new Color32(241, 244, 246, 255);
        internal static Color Ink => EditorGUIUtility.isProSkin ? new Color32(238, 242, 245, 255) : new Color32(31, 41, 48, 255);
        internal static Color Muted => EditorGUIUtility.isProSkin ? new Color32(183, 194, 202, 255) : new Color32(78, 93, 104, 255);
        internal static Color Accent => EditorGUIUtility.isProSkin ? new Color32(87, 216, 191, 255) : new Color32(5, 110, 96, 255);
        private static readonly Color Brand = new Color32(8, 122, 110, 255);
        internal static Color Tint => Color.Lerp(Surface, Accent, .095f);
        private static GUIStyle _panel;
        private static GUIStyle _plain;
        private static GUIStyle _label;

        // 使用纯色纹理配合 GUI.backgroundColor，避免在每次重绘时创建纹理。
        private static GUIStyle Panel => _panel ?? (_panel = new GUIStyle
        {
            normal = { background = Texture2D.whiteTexture },
            padding = new RectOffset(14, 14, 10, 12),
            margin = new RectOffset(0, 0, 0, 0)
        });

        internal static void BeginPanel(string title, params GUILayoutOption[] options)
        {
            var bg = GUI.backgroundColor;
            GUI.backgroundColor = Surface;
            EditorGUILayout.BeginVertical(Panel, options);
            GUI.backgroundColor = bg;
            var line = GUILayoutUtility.GetRect(1, 23, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(new Rect(line.x, line.y + 5, 3, 13), Accent);
            Label(new Rect(line.x + 10, line.y, line.width - 10, line.height), title, Ink, 12, true);
            GUILayout.Space(5);
        }

        internal static void Label(Rect rect, string text, Color color, int size, bool bold = false, bool center = false)
        {
            if (_label == null) _label = new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip };
            _label.normal.textColor = color;
            _label.fontSize = size;
            _label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            _label.alignment = center ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            GUI.Label(rect, text, _label);
        }

        private static GUIStyle Plain => _plain ?? (_plain = new GUIStyle(GUIStyle.none));

        internal static bool Primary(string text, float height = 32f)
        {
            var r = GUILayoutUtility.GetRect(EditorStyles.boldLabel.CalcSize(new GUIContent(text)).x + 18, height, GUILayout.ExpandWidth(true));
            bool hover = r.Contains(Event.current.mousePosition) && GUI.enabled;
            // 显式使用 Color，避免旧编译器在 Color32 与 Color 之间双向推断。
            EditorGUI.DrawRect(r, !GUI.enabled ? Color.Lerp(Surface, Muted, .25f) :
                hover ? (Color)new Color32(5, 143, 127, 255) : Brand);
            Label(r, text, GUI.enabled ? Color.white : Muted, 12, true, true);
            if (GUI.enabled) EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
            return GUI.Button(r, GUIContent.none, Plain);
        }

        internal static void Header(string title, string subtitle, bool bridgeButton, bool busy)
        {
            var rect = GUILayoutUtility.GetRect(1, 58, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(rect, Surface);
            // 两层错落的画框，与设计端的标志共用配色。
            float x = rect.x + 16, y = rect.y + 12;
            EditorGUI.DrawRect(new Rect(x, y, 34, 34), Brand);
            Frame(new Rect(x + 6, y + 12, 15, 15), new Color32(165, 229, 220, 255));
            Frame(new Rect(x + 13, y + 6, 15, 15), Color.white);
            var language = new Rect(rect.xMax - 78, rect.y + 17, 62, 24);
            var service = new Rect(language.x - 126, language.y, 116, 24);
            float width = (bridgeButton ? service.x : language.x) - x - 48;
            Label(new Rect(x + 44, y - 3, width, 21), title, Ink, 16, true);
            Label(new Rect(x + 44, y + 17, width, 18), subtitle, Muted, 11);
            if (bridgeButton)
            {
                bool online = Figma2UnityBridgeClient.Connected;
                EditorGUI.DrawRect(service, online ? Tint : Canvas);
                EditorGUI.DrawRect(new Rect(service.x + 9, service.y + 9, 6, 6), online ? Accent : Muted);
                Label(new Rect(service.x + 18, service.y, 96, 24), online ? L("已连接 AI Bridge", "Bridge online") :
                    L("打开 AI Bridge", "Open AI Bridge"), online ? Accent : Ink, 11, true, true);
                EditorGUIUtility.AddCursorRect(service, MouseCursor.Link);
                if (GUI.Button(service, new GUIContent("", L("打开连接中心", "Open connection center")), Plain))
                    Figma2UnityBridgeWindow.Open();
            }
            using (new EditorGUI.DisabledScope(busy))
                if (GUI.Button(language, FigmaLocalization.IsEnglish ? "中文" : "English"))
                    FigmaLocalization.ToggleLanguage();
        }

        private static void Frame(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 2), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 2, rect.width, 2), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 2, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 2, rect.y, 2, rect.height), color);
        }

        internal static int Tabs(int active, string[] names)
        {
            var row = GUILayoutUtility.GetRect(1, 36, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(row, Surface);
            float width = Mathf.Min(145, (row.width - 24) / names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                var r = new Rect(row.x + 12 + width * i, row.y, width, row.height);
                if (i == active)
                    EditorGUI.DrawRect(new Rect(r.x + 5, r.yMax - 3, width - 10, 3), Accent);
                Label(r, names[i], i == active ? Accent : Muted, 12, i == active, true);
                EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
                if (GUI.Button(r, GUIContent.none, Plain)) active = i;
            }
            return active;
        }
    }
}
