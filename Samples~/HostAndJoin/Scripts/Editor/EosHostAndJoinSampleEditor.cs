using UnityEditor;

namespace Nucleus.Integrations.EOS.Samples.HostAndJoin.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="EosHostAndJoinSample"/>.
    /// </summary>
    [CustomEditor(typeof(EosHostAndJoinSample))]
    public class EosHostAndJoinSampleEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(disabled: true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));

            EditorGUILayout.HelpBox("To run two instances on one machine, log one in with Dev Auth and the other with its Device ID, so each has its own Product User ID.", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_eosNetworkTransport"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_guiSkin"));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Dev Auth", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_devAuthHost"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_devAuthCredentialName"));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Device ID", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_displayName"));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Payload test", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_payloadByteCount"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_burstPayloadCount"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_outgoingQueueMaximumKibibytes"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
