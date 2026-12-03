using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Yaui.Editor
{
    /// <summary>
    /// The references of a text-serialized scene or prefab to contents, read from the file before Unity loads it.
    /// Unity drops a reference whose field type does not match the object (a field of type
    /// <see cref="YauiElement"/> that held an image of 0.4) when it loads the file, and writes it as none when it
    /// saves the file again. After the migration saved the file, <see cref="Restore"/> points the references that
    /// became none at the element next to the content they held.
    /// </summary>
    internal sealed class YauiMigrationReferences
    {
        private readonly struct Reference
        {
            public readonly string Component;
            public readonly string Path;
            public readonly string Target;
            public readonly string TargetGuid;

            public Reference(string component, string path, string target, string targetGuid)
            {
                Component = component;
                Path = path;
                Target = target;
                TargetGuid = targetGuid;
            }
        }

        private static readonly Regex DocumentHeader = new(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled);
        private static readonly Regex ScriptGuid = new(@"m_Script: \{fileID: 11500000, guid: ([0-9a-f]{32})",
            RegexOptions.Compiled);
        private static readonly Regex GameObjectOf = new(@"^  m_GameObject: \{fileID: (-?\d+)\}", RegexOptions.Compiled);
        private static readonly Regex ComponentEntry = new(@"^  - component: \{fileID: (-?\d+)\}", RegexOptions.Compiled);
        private static readonly Regex ObjectReference =
            new(@"^\{fileID: (-?\d+)(?:, guid: ([0-9a-f]{32}), type: \d+)?\}$", RegexOptions.Compiled);

        private readonly string _path;
        private readonly List<Reference> _references = new();

        private YauiMigrationReferences(string path)
        {
            _path = path;
        }

        public bool IsEmpty => _references.Count == 0;

        /// <summary>
        /// Reads the references of the file at <paramref name="path"/> to components whose script is one of
        /// <paramref name="contentScripts"/>, in the file itself or in the files given by GUID.
        /// </summary>
        public static YauiMigrationReferences Collect(string path, ICollection<string> contentScripts,
            Func<string, string> pathOfGuid)
        {
            var result = new YauiMigrationReferences(path);
            if (!TryRead(path, out var documents)) return result;

            var others = new Dictionary<string, Dictionary<string, Document>>();
            foreach (var document in documents.Values)
            {
                if (document.Class != "114") continue;

                foreach (var (propertyPath, value, _) in document.References())
                {
                    var match = ObjectReference.Match(value);
                    if (!match.Success || match.Groups[1].Value == "0") continue;

                    var target = match.Groups[1].Value;
                    var guid = match.Groups[2].Success ? match.Groups[2].Value : null;
                    Dictionary<string, Document> targetFile = documents;
                    if (guid != null && !others.TryGetValue(guid, out targetFile))
                    {
                        var otherPath = pathOfGuid(guid);
                        targetFile = otherPath != null && TryRead(otherPath, out var read) ? read : null;
                        others[guid] = targetFile;
                    }

                    if (targetFile == null || !targetFile.TryGetValue(target, out var targetDocument) ||
                        targetDocument.Script == null || !contentScripts.Contains(targetDocument.Script))
                        continue;

                    result._references.Add(new Reference(document.Id, propertyPath, target, guid));
                }
            }

            return result;
        }

        /// <summary>
        /// Points the references that became none in the saved file at the element next to the content they held.
        /// Returns the number of references restored.
        /// </summary>
        public int Restore(string elementScript, Func<string, string> pathOfGuid, List<string> warnings)
        {
            if (IsEmpty || !TryRead(_path, out var documents)) return 0;

            var lines = new List<string>(File.ReadAllLines(_path));
            var restored = 0;
            foreach (var reference in _references)
            {
                if (!documents.TryGetValue(reference.Component, out var document)) continue;

                var line = -1;
                string value = null;
                foreach (var (propertyPath, v, index) in document.References())
                    if (propertyPath == reference.Path)
                    {
                        line = index;
                        value = v;
                        break;
                    }

                // A field of the type of the content kept its reference.
                if (line < 0 || value != "{fileID: 0}") continue;

                var targetFile = documents;
                if (reference.TargetGuid != null)
                {
                    var otherPath = pathOfGuid(reference.TargetGuid);
                    if (otherPath == null || !TryRead(otherPath, out targetFile)) continue;
                }

                var element = ElementNextTo(targetFile, reference.Target, elementScript);
                if (element == null)
                {
                    warnings.Add($"{_path}: {reference.Path} of {reference.Component} held a content without element.");
                    continue;
                }

                var replacement = reference.TargetGuid != null
                    ? $"{{fileID: {element}, guid: {reference.TargetGuid}, type: 3}}"
                    : $"{{fileID: {element}}}";
                var text = lines[line];
                var at = text.LastIndexOf(value, StringComparison.Ordinal);
                lines[line] = text.Substring(0, at) + replacement + text.Substring(at + value.Length);
                restored++;
            }

            if (restored > 0) File.WriteAllText(_path, string.Join("\n", lines) + "\n");

            return restored;
        }

        private static string ElementNextTo(Dictionary<string, Document> documents, string content, string elementScript)
        {
            if (!documents.TryGetValue(content, out var document) || document.GameObject == null ||
                !documents.TryGetValue(document.GameObject, out var gameObject))
                return null;

            foreach (var component in gameObject.Components)
                if (documents.TryGetValue(component, out var c) && c.Script == elementScript)
                    return component;

            return null;
        }

        private static bool TryRead(string path, out Dictionary<string, Document> documents)
        {
            documents = null;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path);
            }
            catch (IOException)
            {
                return false;
            }

            if (lines.Length == 0 || !lines[0].StartsWith("%YAML", StringComparison.Ordinal)) return false;

            documents = new Dictionary<string, Document>();
            Document current = null;
            for (var i = 0; i < lines.Length; i++)
            {
                var header = DocumentHeader.Match(lines[i]);
                if (header.Success)
                {
                    current = new Document(header.Groups[1].Value, header.Groups[2].Value, lines, i + 1);
                    documents[current.Id] = current;
                    continue;
                }

                if (current == null) continue;

                current.End = i + 1;
                var script = ScriptGuid.Match(lines[i]);
                if (script.Success) current.Script = script.Groups[1].Value;

                var gameObject = GameObjectOf.Match(lines[i]);
                if (gameObject.Success) current.GameObject = gameObject.Groups[1].Value;

                var component = ComponentEntry.Match(lines[i]);
                if (component.Success) current.Components.Add(component.Groups[1].Value);
            }

            return true;
        }

        private sealed class Document
        {
            public readonly string Class;
            public readonly string Id;
            public readonly List<string> Components = new();
            public string Script;
            public string GameObject;
            public int End;

            private readonly string[] _lines;
            private readonly int _start;

            public Document(string @class, string id, string[] lines, int start)
            {
                Class = @class;
                Id = id;
                _lines = lines;
                _start = start;
                End = start;
            }

            private sealed class Level
            {
                public int Indent;
                public string Segment;
                public bool IsItem;
                public int Count;
            }

            /// <summary>The values that look like object references, with their property paths and line indices.</summary>
            public IEnumerable<(string Path, string Value, int Line)> References()
            {
                var stack = new List<Level>();
                // The first line is the type of the object ("MonoBehaviour:").
                for (var i = _start + 1; i < End; i++)
                {
                    var line = _lines[i];
                    var indent = line.Length - line.TrimStart(' ').Length;
                    var text = line.Substring(indent);
                    if (text.Length == 0) continue;

                    if (text.StartsWith("- ", StringComparison.Ordinal))
                    {
                        while (stack.Count > 0 && (stack[^1].Indent > indent || (stack[^1].IsItem &&
                                   stack[^1].Indent == indent)))
                            stack.RemoveAt(stack.Count - 1);

                        if (stack.Count == 0) continue;

                        var list = stack[^1];
                        stack.Add(new Level
                        {
                            Indent = indent, Segment = $"Array.data[{list.Count++}]", IsItem = true
                        });
                        text = text.Substring(2);
                        if (text.StartsWith("{", StringComparison.Ordinal))
                        {
                            yield return (PathOf(stack, null), text, i);
                            continue;
                        }

                        // The first field of an item that is a structure.
                        indent += 2;
                    }

                    var colon = text.IndexOf(':');
                    if (colon <= 0) continue;

                    var key = text.Substring(0, colon);
                    var value = text.Substring(colon + 1).Trim();
                    while (stack.Count > 0 && stack[^1].Indent >= indent && !(stack[^1].IsItem &&
                               stack[^1].Indent < indent))
                        stack.RemoveAt(stack.Count - 1);

                    if (value.Length == 0)
                    {
                        stack.Add(new Level { Indent = indent, Segment = key });
                        continue;
                    }

                    if (value.StartsWith("{fileID:", StringComparison.Ordinal)) yield return (PathOf(stack, key), value, i);
                }
            }

            private static string PathOf(List<Level> stack, string key)
            {
                var parts = new List<string>();
                foreach (var level in stack) parts.Add(level.Segment);
                if (key != null) parts.Add(key);
                return string.Join(".", parts);
            }
        }
    }
}
