using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter
{
    /// <summary>用完整状态图替换默认图，避免半透明选中图与底图重复叠加。</summary>
    [RequireComponent(typeof(Toggle), typeof(Image))]
    [DisallowMultipleComponent]
    public sealed class FigmaToggleSprite : MonoBehaviour
    {
        public Sprite normal;
        public Sprite selected;

        private void OnEnable()
        {
            var toggle = GetComponent<Toggle>();
            toggle.onValueChanged.AddListener(Apply);
            Apply(toggle.isOn);
        }

        private void OnDisable() => GetComponent<Toggle>().onValueChanged.RemoveListener(Apply);

        /// <summary>根据当前开关状态同步显示。</summary>
        public void Apply(bool isOn) => GetComponent<Image>().sprite = isOn ? selected : normal;
    }
}
