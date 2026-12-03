using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Yaui.Editor
{
    /// <summary>
    /// Moves the element data of YAUI 0.4 to an element next to each content. Up to 0.4, images and texts derived
    /// from <see cref="YauiElement"/> and serialized its layout, box, transform, opacity, clip, raycast target and
    /// material themselves; they are now contents (<see cref="YauiContent"/>) next to an element.
    /// </summary>
    /// <remarks>
    /// For each content, the migration adds a <see cref="YauiElement"/> above it if there is none and copies the data
    /// to it. It then points at the element the references that went to the content: fields of type
    /// <see cref="YauiElement"/> (which Unity drops when it loads the file, so they are read from the file first, see
    /// <see cref="YauiMigrationReferences"/>), and persistent calls of UnityEvents to members of
    /// <see cref="YauiElement"/>. Overrides of the data in prefab instances move to the element of the prefab.
    /// Prefabs are migrated before the scenes and the prefabs that use them. Animation clips that animate the data on
    /// a content are not changed.
    /// </remarks>
    internal static class YauiMigration
    {
        internal const string MenuPath = "Tools > YAUI > Migrate 0.4 Elements";

        private const string ElementPPtr = "PPtr<$" + nameof(YauiElement) + ">";

        [MenuItem("Tools/YAUI/Migrate 0.4 Elements...")]
        private static void MigrateProjectMenu()
        {
            if (!EditorUtility.DisplayDialog("Migrate YAUI 0.4 elements",
                    "Opens and saves the prefabs and scenes under Assets that use YAUI contents. Back up the project " +
                    "first.", "Migrate", "Cancel"))
                return;

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            MigrateProject().Log();
        }

        /// <summary>Migrates and saves the prefabs, then the scenes, under Assets.</summary>
        internal static Report MigrateProject()
        {
            var report = new Report();
            var setup = EditorSceneManager.GetSceneManagerSetup();
            var contentScripts = new HashSet<string>(ContentScriptGuids());
            var markers = new List<string>(contentScripts);
            var elementScript = ScriptGuid(typeof(YauiElement));

            // Prefabs that hold contents, or use such prefabs, are what scenes and other prefabs may refer to.
            foreach (var path in PrefabsInDependencyOrder())
            {
                if (!MayUseContents(path, markers)) continue;

                markers.Add(AssetDatabase.AssetPathToGUID(path));
                var references = YauiMigrationReferences.Collect(path, contentScripts, PathOfGuid);
                var root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    if (!Migrate(new[] { root }, path, report) && references.IsEmpty) continue;

                    PrefabUtility.SaveAsPrefabAsset(root, path);
                    report.Saved.Add(path);
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }

                if (Restore(references, path, elementScript, report))
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }

            // The scenes are written again once none of them is open.
            var saved = new List<(string Path, YauiMigrationReferences References)>();
            try
            {
                foreach (var guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!MayUseContents(path, markers)) continue;

                    var references = YauiMigrationReferences.Collect(path, contentScripts, PathOfGuid);
                    var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    if (!Migrate(scene.GetRootGameObjects(), path, report) && references.IsEmpty) continue;

                    EditorSceneManager.SaveScene(scene);
                    report.Saved.Add(path);
                    saved.Add((path, references));
                }

                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                foreach (var (path, references) in saved)
                    if (Restore(references, path, elementScript, report))
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }
            finally
            {
                if (setup.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(setup);
            }

            return report;
        }

        private static bool Restore(YauiMigrationReferences references, string path, string elementScript,
            Report report)
        {
            var restored = references.Restore(elementScript, PathOfGuid, report.Warnings);
            report.References += restored;
            return restored > 0;
        }

        private static string PathOfGuid(string guid)
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : path;
        }

        private static string ScriptGuid(Type type)
        {
            foreach (var script in MonoImporter.GetAllRuntimeMonoScripts())
                if (script.GetClass() == type &&
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out var guid, out long _))
                    return guid;

            return null;
        }

        private static bool Migrate(IReadOnlyList<GameObject> roots, string context, Report report)
        {
            var changed = false;
            var instances = new HashSet<GameObject>();
            foreach (var root in roots)
            foreach (var content in root.GetComponentsInChildren<YauiContent>(true))
            {
                if (!PrefabUtility.IsPartOfPrefabInstance(content))
                {
                    changed |= MigrateContent(content, context, report);
                    continue;
                }

                // The element comes from the prefab, migrated first.
                instances.Add(PrefabUtility.GetOutermostPrefabInstanceRoot(content));
                if (content.GetComponent<YauiElement>() == null)
                    report.Warn(context, content, "The prefab has no YauiElement: migrate " +
                                                  $"{PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(content)} first.");
            }

            foreach (var instance in instances) changed |= MigrateOverrides(instance, context, report);

            foreach (var root in roots)
            foreach (var component in root.GetComponentsInChildren<Component>(true))
                if (component != null && component is not Transform)
                    changed |= Retarget(component, context, report);

            return changed;
        }

        private static bool MigrateContent(YauiContent content, string context, Report report)
        {
            if (!content.HasLegacyElementData) return false;

            var element = content.GetComponent<YauiElement>();
            if (element == null)
            {
                element = content.gameObject.AddComponent<YauiElement>();
                MoveAbove(element, content);
            }

            var from = new SerializedObject(content);
            var to = new SerializedObject(element);
            foreach (var name in YauiContent.LegacyElementFields)
            {
                var property = from.FindProperty(name);
                if (property != null) to.CopyFromSerializedProperty(property);
            }

            to.ApplyModifiedPropertiesWithoutUndo();
            content.ClearLegacyElementData();
            EditorUtility.SetDirty(content);
            report.Contents++;
            return true;
        }

        /// <summary>Puts the element above the content in the Inspector, like a RectTransform above a Graphic.</summary>
        private static void MoveAbove(Component element, Component content)
        {
            var components = new List<Component>();
            content.GetComponents(components);
            var steps = components.IndexOf(element) - components.IndexOf(content);
            for (var i = 0; i < steps; i++) ComponentUtility.MoveComponentUp(element);
        }

        /// <summary>
        /// Moves the overrides of the element data of the contents in a prefab instance to the element of the prefab.
        /// </summary>
        private static bool MigrateOverrides(GameObject instance, string context, Report report)
        {
            var modifications = PrefabUtility.GetPropertyModifications(instance);
            if (modifications == null) return false;

            var changed = false;
            foreach (var modification in modifications)
            {
                // An override of a field of type YauiElement that holds a content.
                if (modification.objectReference is YauiContent held && modification.target != null)
                {
                    var field = new SerializedObject(modification.target).FindProperty(modification.propertyPath);
                    var heldElement = held.GetComponent<YauiElement>();
                    if (field != null && field.type == ElementPPtr && heldElement != null)
                    {
                        modification.objectReference = heldElement;
                        changed = true;
                        report.References++;
                    }
                }

                if (modification.target is not YauiContent content || !IsLegacyPath(modification.propertyPath))
                    continue;

                var element = content.GetComponent<YauiElement>();
                if (element == null)
                {
                    report.Warn(context, instance, $"The prefab of {content.name} has no YauiElement: migrate " +
                                                   $"{AssetDatabase.GetAssetPath(content)} first.");
                    continue;
                }

                modification.target = element;
                changed = true;
            }

            if (!changed) return false;

            PrefabUtility.SetPropertyModifications(instance, modifications);
            report.Overrides++;
            return true;
        }

        private static bool IsLegacyPath(string path)
        {
            var end = path.IndexOf('.');
            var field = end < 0 ? path : path.Substring(0, end);
            return Array.IndexOf(YauiContent.LegacyElementFields, field) >= 0;
        }

        /// <summary>Points the references of a component that went to a content at the content's element.</summary>
        private static bool Retarget(Component component, string context, Report report)
        {
            var serialized = new SerializedObject(component);
            var property = serialized.GetIterator();
            var changed = false;
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference ||
                    property.objectReferenceValue is not YauiContent content)
                    continue;

                // Fields of type YauiElement lost their references when the file was loaded; see
                // YauiMigrationReferences. Persistent calls keep theirs (their target is any object).
                if (property.name != "m_Target" || !IsCallToElement(serialized, property, content)) continue;

                var element = content.GetComponent<YauiElement>();
                if (element == null)
                {
                    report.Warn(context, component,
                        $"{property.propertyPath} refers to {content.name}, which has no YauiElement.");
                    continue;
                }

                property.objectReferenceValue = element;
                var typeName = Sibling(serialized, property, "m_TargetAssemblyTypeName");
                if (typeName != null)
                    typeName.stringValue =
                        $"{typeof(YauiElement).FullName}, {typeof(YauiElement).Assembly.GetName().Name}";

                changed = true;
                report.References++;
            }

            if (changed) serialized.ApplyModifiedPropertiesWithoutUndo();

            return changed;
        }

        /// <summary>Whether a persistent call on a content calls a member that only the element has.</summary>
        private static bool IsCallToElement(SerializedObject serialized, SerializedProperty target, YauiContent content)
        {
            var method = Sibling(serialized, target, "m_MethodName");
            if (method == null || string.IsNullOrEmpty(method.stringValue)) return false;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            return typeof(YauiElement).GetMember(method.stringValue, flags).Length > 0 &&
                   content.GetType().GetMember(method.stringValue, flags).Length == 0;
        }

        private static SerializedProperty Sibling(SerializedObject serialized, SerializedProperty property,
            string name)
        {
            var path = property.propertyPath;
            return serialized.FindProperty(path.Substring(0, path.Length - property.name.Length) + name);
        }

        /// <summary>The GUIDs of the scripts of the content types.</summary>
        private static IEnumerable<string> ContentScriptGuids()
        {
            foreach (var script in MonoImporter.GetAllRuntimeMonoScripts())
            {
                var type = script.GetClass();
                if (type == null || !typeof(YauiContent).IsAssignableFrom(type)) continue;

                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out var guid, out long _))
                    yield return guid;
            }
        }

        /// <summary>
        /// Whether a text-serialized asset mentions a content script or a migrated prefab. Binary assets may.
        /// </summary>
        private static bool MayUseContents(string path, List<string> guids)
        {
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (IOException)
            {
                return true;
            }

            if (!text.StartsWith("%YAML", StringComparison.Ordinal)) return true;

            foreach (var guid in guids)
                if (text.Contains(guid, StringComparison.Ordinal))
                    return true;

            return false;
        }

        /// <summary>The prefabs under Assets, each after the prefabs it nests or is a variant of.</summary>
        private static List<string> PrefabsInDependencyOrder()
        {
            var paths = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
                paths.Add(AssetDatabase.GUIDToAssetPath(guid));

            var prefabs = new HashSet<string>(paths);
            var ordered = new List<string>();
            var visited = new HashSet<string>();
            foreach (var path in paths) Visit(path);
            return ordered;

            void Visit(string path)
            {
                if (!visited.Add(path)) return;

                foreach (var dependency in AssetDatabase.GetDependencies(path, false))
                    if (prefabs.Contains(dependency))
                        Visit(dependency);

                ordered.Add(path);
            }
        }

        internal sealed class Report
        {
            public int Contents;
            public int Overrides;
            public int References;
            public readonly List<string> Saved = new();
            public readonly List<string> Warnings = new();

            public void Warn(string context, Object target, string message)
            {
                Warnings.Add($"{context}: {target.name}: {message}");
            }

            public void Log()
            {
                var text = new StringBuilder();
                text.Append($"[YAUI] Migrated {Contents} contents, {Overrides} prefab instances and " +
                            $"{References} references.");
                foreach (var path in Saved) text.Append("\nSaved ").Append(path);
                foreach (var warning in Warnings) text.Append("\nWarning: ").Append(warning);
                if (Warnings.Count > 0)
                    Debug.LogWarning(text);
                else
                    Debug.Log(text);
            }
        }
    }
}
