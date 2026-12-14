using UnityEditor;

namespace Nucleus.Integrations.EOS.Samples.HostMigration.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="MigrationAvatar"/>.
    /// </summary>
    [CustomEditor(typeof(MigrationAvatar))]
    public class MigrationAvatarEditor : UnityEditor.Editor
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
