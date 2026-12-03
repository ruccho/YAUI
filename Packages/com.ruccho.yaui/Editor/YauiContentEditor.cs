using UnityEditor;

namespace Yaui.Editor
{
    /// <summary>
    /// The inspector of contents: their own properties, and a notice while a content still holds the element data of
    /// 0.4, which <see cref="YauiMigration"/> moves to the element.
    /// </summary>
    [CustomEditor(typeof(YauiContent), true)]
    [CanEditMultipleObjects]
    internal class YauiContentEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawLegacyNotice();
            var iterator = serializedObject.GetIterator();
            for (var enter = true; iterator.NextVisible(enter); enter = false)
                if (iterator.name != "m_Script" && !DrawProperty(iterator))
                    EditorGUILayout.PropertyField(iterator, true);

            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>Draws a property in its own way, or returns false for the default field.</summary>
        protected virtual bool DrawProperty(SerializedProperty property)
        {
            return false;
        }

        private void DrawLegacyNotice()
        {
            foreach (var t in targets)
            {
                if (t is not YauiContent { HasLegacyElementData: true }) continue;

                EditorGUILayout.HelpBox(
                    "This component holds the layout and the box of YAUI 0.4, when it was an element itself. Run " +
                    YauiMigration.MenuPath + " to move them to the YauiElement.", MessageType.Warning);
                return;
            }
        }
    }
}
