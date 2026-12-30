using UnityEngine;

namespace FigmaUiImporter.Editor.Tests
{
    /// <summary>验证业务 ScriptableObject 对页面对象和组件的跨文件引用。</summary>
    public sealed class FigmaReferenceFixture : ScriptableObject
    {
        public GameObject target;
        public Component view;
        public int revision;
    }
}
