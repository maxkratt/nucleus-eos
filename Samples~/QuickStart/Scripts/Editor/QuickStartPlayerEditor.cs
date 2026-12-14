using UnityEditor;

namespace Nucleus.Integrations.EOS.Samples.QuickStart.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="QuickStartPlayer"/>.
    /// </summary>
    [CustomEditor(typeof(QuickStartPlayer))]
    public class QuickStartPlayerEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(disabled: true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));

            EditorGUILayout.PropertyField(serializedObject.FindProperty("_moveSpeed"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
