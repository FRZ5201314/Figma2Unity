using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>从 Director 的实际绑定找到轨道目标。使用序列化字段，未安装 Timeline 的工程无需引用额外程序集。</summary>
    internal sealed partial class FigmaAnimationAudit
    {
        private static readonly Type Director = Type.GetType("UnityEngine.Playables.PlayableDirector, UnityEngine.DirectorModule");

        private static Transform Target(Object obj) => obj is GameObject go ? go.transform :
            obj is Component component ? component.transform : null;

        private static SerializedProperty Required(SerializedProperty property, string label)
        {
            if (property == null) throw new InvalidDataException("Unsupported Timeline layout: " + label);
            return property;
        }

        private void Track(Object track, Transform target, string label, HashSet<Object> seen)
        {
            if (!seen.Add(track)) throw new InvalidDataException("Cyclic Timeline track: " + label);
            Stamp(track);
            if (track.GetType().FullName != "UnityEngine.Timeline.AnimationTrack") return;
            using (var data = new SerializedObject(track))
            {
                // 轨道的无限片段和普通片段两种模式都可保存相对路径。覆盖轨道继承父级 Animator。
                var infinite = Required(data.FindProperty("m_InfiniteClip"), label);
                if (infinite.objectReferenceValue is AnimationClip clip) CheckClip(target, clip, label, "timeline");
                else if (infinite.objectReferenceInstanceIDValue != 0)
                    throw new InvalidDataException("Missing Timeline infinite clip: " + label);

                var clips = Required(data.FindProperty("m_Clips"), label);
                for (int i = 0; i < clips.arraySize; i++)
                {
                    var playable = Required(clips.GetArrayElementAtIndex(i).FindPropertyRelative("m_Asset"), label).objectReferenceValue;
                    if (!playable || playable.GetType().FullName != "UnityEngine.Timeline.AnimationPlayableAsset")
                        throw new InvalidDataException("Unsupported animation playable: " + label);
                    Stamp(playable);
                    using (var asset = new SerializedObject(playable))
                        CheckClip(target, Required(asset.FindProperty("m_Clip"), label).objectReferenceValue as AnimationClip,
                            label, "timeline");
                }
                var children = Required(data.FindProperty("m_Children"), label);
                for (int i = 0; i < children.arraySize; i++)
                {
                    var child = children.GetArrayElementAtIndex(i).objectReferenceValue;
                    if (!child) throw new InvalidDataException("Missing Timeline subtrack: " + label);
                    Track(child, target, label + " / " + child.name, seen);
                }
            }
        }

        // Control 等轨道通过暴露表绑定场景对象。直接引用允许改名换组，删除目标仍须拦截。
        private void InspectExposed(SerializedObject data, Component director, Object timeline, string asset)
        {
            var refs = Required(data.FindProperty("m_ExposedReferences"), asset);
            var end = refs.GetEndProperty();
            while (refs.Next(true) && !SerializedProperty.EqualContents(refs, end))
            {
                if (refs.propertyType != SerializedPropertyType.ObjectReference) continue;
                var target = Target(refs.objectReferenceValue);
                if (!target || !Related(target)) continue;
                CheckSaved(director, asset);
                Stamp(timeline);
                string label = asset + " / " + timeline.name + " / Exposed " + refs.propertyPath;
                stamps.Add(label + "|" + GlobalObjectId.GetGlobalObjectIdSlow(target));
                Curve(target, "", label, "timeline");
            }
        }

        private void InspectDirectors(GameObject root, string asset)
        {
            if (Director == null) return;
            foreach (var director in root.GetComponentsInChildren(Director, true))
            {
                try
                {
                    using (var data = new SerializedObject(director))
                    {
                        var timeline = Required(data.FindProperty("m_PlayableAsset"), asset).objectReferenceValue;
                        if (!timeline || timeline.GetType().FullName != "UnityEngine.Timeline.TimelineAsset") continue;
                        InspectExposed(data, director, timeline, asset);
                        var bindings = Required(data.FindProperty("m_SceneBindings"), asset);
                        for (int i = 0; i < bindings.arraySize; i++)
                        {
                            var binding = bindings.GetArrayElementAtIndex(i);
                            var target = Target(Required(binding.FindPropertyRelative("value"), asset).objectReferenceValue);
                            if (!target || !Related(target)) continue;
                            var track = Required(binding.FindPropertyRelative("key"), asset).objectReferenceValue;
                            if (!track) throw new InvalidDataException("Missing bound Timeline track: " + asset);
                            CheckSaved(director, asset);
                            Stamp(timeline);
                            string label = asset + " / " + timeline.name + " / " + track.name;
                            // 绑定可能落在同名的另一个实例上，审批同时关联轨道和目标的持久身份。
                            stamps.Add(label + "|" + GlobalObjectId.GetGlobalObjectIdSlow(track) + "|" +
                                GlobalObjectId.GetGlobalObjectIdSlow(target));
                            Curve(target, "", label, "timeline");
                            Track(track, target, label, new HashSet<Object>());
                        }
                    }
                }
                catch (Exception e)
                {
                    if (describe && !item.structureReview.Exists(r => r.kind == "timelineBlocked"))
                        item.structureReview.Add(new FigmaStructureReview {
                            kind = "timelineBlocked", source = "timeline", detail = e.Message
                        });
                    throw;
                }
            }
        }
    }
}
