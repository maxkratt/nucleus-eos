using UnityEditor;

namespace Nucleus.Integrations.EOS.Samples.HostMigration.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="MigrationOrbiter"/>.
    /// </summary>
    [CustomEditor(typeof(MigrationOrbiter))]
    public class MigrationOrbiterEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(disabled: true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));

            EditorGUILayout.PropertyField(serializedObject.FindProperty("_degreesPerSecond"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
