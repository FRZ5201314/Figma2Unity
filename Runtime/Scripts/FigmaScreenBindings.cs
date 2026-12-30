using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter
{
    /// <summary>按配方中的稳定字段名访问界面，不依赖图层顺序或显示名称。</summary>
    [DisallowMultipleComponent]
    public sealed class FigmaScreenBindings : MonoBehaviour
    {
        [Serializable]
        private sealed class Entry
        {
            public string key;
            public GameObject target;
            public Slider percentSource;
        }

        [SerializeField] private List<Entry> entries = new List<Entry>();

        /// <summary>供导入器登记目标。百分比使用真实进度，保留原始文字在清单中。</summary>
        public void Register(string key, GameObject target, Slider percentSource)
        {
            if (string.IsNullOrEmpty(key) || !target || entries.Exists(e => e.key == key))
                throw new ArgumentException("Invalid binding: " + key);
            entries.Add(new Entry { key = key, target = target, percentSource = percentSource });
            if (percentSource)
            {
                if (isActiveAndEnabled && Application.isPlaying) percentSource.onValueChanged.AddListener(RefreshPercent);
                RefreshPercent(0);
            }
        }

        /// <summary>获取按钮、开关、文本等目标组件，由业务代码管理事件订阅和解绑。</summary>
        public T Get<T>(string key) where T : Component
        {
            foreach (var e in entries)
                if (e.key == key && e.target) return e.target.GetComponent<T>();
            return null;
        }

        /// <summary>查询指定百分比文字的实际滑块来源。独立文字、缺键或 PNG 回退均返回 null。</summary>
        public Slider GetPercentSource(string key)
        {
            foreach (var e in entries)
                if (e.key == key && e.target && e.percentSource && e.target.GetComponent<TMP_Text>())
                    return e.percentSource;
            return null;
        }

        /// <summary>仅修改可编辑的独立文字，PNG 回退或联动百分比返回 false。</summary>
        public bool SetText(string key, string value)
        {
            if (entries.Exists(e => e.key == key && e.percentSource)) return false;
            var text = Get<TMP_Text>(key);
            if (!text) return false;
            text.text = value ?? string.Empty;
            return true;
        }

        /// <summary>设置归一化进度，同步滑块和百分比，包括未激活的界面。</summary>
        public bool SetProgress(string key, float value)
        {
            var slider = Get<Slider>(key);
            if (!slider || float.IsNaN(value) || float.IsInfinity(value)) return false;
            slider.normalizedValue = Mathf.Clamp01(value);
            RefreshPercent(0);
            return true;
        }

        private void OnEnable()
        {
            foreach (var e in entries)
                if (e.percentSource) e.percentSource.onValueChanged.AddListener(RefreshPercent);
            RefreshPercent(0);
        }

        private void OnDisable()
        {
            foreach (var e in entries)
                if (e.percentSource) e.percentSource.onValueChanged.RemoveListener(RefreshPercent);
        }

        private void RefreshPercent(float unused)
        {
            foreach (var e in entries)
            {
                if (!e.percentSource || !e.target) continue;
                var text = e.target.GetComponent<TMP_Text>();
                if (text) text.text = Mathf.RoundToInt(e.percentSource.normalizedValue * 100f) + "%";
            }
        }
    }
}
