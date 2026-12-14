using UnityEditor;

namespace Nucleus.Integrations.EOS.Samples.HostMigration.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="EosHostMigrationSample"/>.
    /// </summary>
    [CustomEditor(typeof(EosHostMigrationSample))]
    public class EosHostMigrationSampleEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(disabled: true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));

            EditorGUILayout.HelpBox("Needs Nucleus Pro. After importing, run Rebuild Network Prefab Collection from the Build tab of Tools > Nucleus. Each instance on one machine needs its own login: one can use the Device ID, the others a Dev Auth credential each.", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_eosNetworkTransport"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_eosHostMigration"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_avatarPrefab"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_orbiterPrefab"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_devAuthCredentialName"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_guiSkin"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
