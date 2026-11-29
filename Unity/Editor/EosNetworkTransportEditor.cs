using Nucleus.Integrations.Unity.Editor;
using UnityEditor;

namespace Nucleus.Integrations.EOS.Unity.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="EosNetworkTransport"/>.
    /// </summary>
    [CustomEditor(typeof(EosNetworkTransport))]
    [CanEditMultipleObjects]
    public class EosNetworkTransportEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            NucleusInspectorGUI.DrawScriptField(serializedObject);

            serializedObject.Update();

            EditorGUILayout.HelpBox("Players reach the host by its Product User ID. Set the platform provider, and on a client the host's ID, on EosTransport in code before connecting.", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_socketName"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_relayControl"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_maximumConnections"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_connectingTimeoutSeconds"));

            serializedObject.ApplyModifiedProperties();
        }
    }
}
