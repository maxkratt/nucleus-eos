using UnityEditor;

namespace Nucleus.Integrations.EOS.Samples.QuickStart.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="EosQuickStartSample"/>.
    /// </summary>
    [CustomEditor(typeof(EosQuickStartSample))]
    public class EosQuickStartSampleEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(disabled: true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));

            EditorGUILayout.HelpBox("After importing, run Rebuild Network Prefab Collection from the Build tab of Tools > Nucleus. To run two instances on one machine, build the player first, then enter a Dev Auth credential here for the Editor.", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_eosNetworkTransport"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_devAuthCredentialName"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_guiSkin"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
