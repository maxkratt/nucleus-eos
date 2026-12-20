using Nucleus.Integrations.Unity.Editor;
using UnityEditor;
using UnityEngine.UIElements;

namespace Nucleus.Integrations.EOS.Unity.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="EosHostMigration"/>: the shared host migration inspector, with what EOS needs of every peer.
    /// </summary>
    [CustomEditor(typeof(EosHostMigration))]
    [CanEditMultipleObjects]
    public class EosHostMigrationEditor : NetworkHostMigrationEditor
    {
        /// <inheritdoc/>
        protected override void BuildServiceSettings(VisualElement rootVisualElement) => rootVisualElement.Add(new HelpBox("Peers find whoever takes over by Product User ID, so every peer must be logged in to the same EOS product before it hosts or joins.", HelpBoxMessageType.None));
    }
}
