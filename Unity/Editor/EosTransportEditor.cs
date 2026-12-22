using System;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Nucleus.Connections;
using Nucleus.Managers.Transports;
using UnityEditor;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Unity.Editor
{
    /// <summary>
    /// Inspector presentation for <see cref="EosTransport"/>. While a server runs, a row at the top shows this peer's Product User
    /// ID with a button that copies it, and live rows show the link, the players' paths and the packet queues. Settings follow under
    /// Connection and Session headers, with the timeout, queue limits and log level in a collapsed Advanced section. While playing the
    /// settings are greyed out, since they were read when the transport was added.
    /// </summary>
    [CustomEditor(typeof(EosTransport))]
    [CanEditMultipleObjects]
    public class EosTransportEditor : UnityEditor.Editor
    {
        /// <summary>
        /// The editor time, in seconds, at which the runtime readout is next refreshed.
        /// </summary>
        private double _nextRuntimeRefreshSeconds;
        /// <summary>
        /// The local user whose ID <see cref="_localUserIdText"/> holds, so the ID is turned into text once per login rather than per refresh.
        /// </summary>
        private ProductUserId _localUserId;
        /// <summary>
        /// The text of <see cref="_localUserId"/>.
        /// </summary>
        private string _localUserIdText = string.Empty;
        /// <summary>
        /// What the host ID row shows and its Copy button copies: this peer's Product User ID while its server runs, or empty otherwise.
        /// </summary>
        private string _hostIdRowText = string.Empty;
        /// <summary>
        /// The text of the row showing the path of this peer's client connection to its host, or empty while the client has no EOS connection to read.
        /// </summary>
        private string _connectionRowText = string.Empty;
        /// <summary>
        /// The text of the row counting the players reached directly and through Epic's relays, or empty while no server runs.
        /// </summary>
        private string _playersRowText = string.Empty;
        /// <summary>
        /// The text of the row showing how full EOS's packet queues are, or empty while EOS cannot report them.
        /// </summary>
        private string _queuesRowText = string.Empty;
        /// <summary>
        /// The bytes in one kilobyte (1,024 bytes), the unit the packet queue limits are entered in.
        /// </summary>
        private const ulong KilobyteBytes = 1024UL;
        /// <summary>
        /// The session key prefix that records whether each section is expanded, followed by the section's title.
        /// </summary>
        private const string SectionExpandedSessionKeyPrefix = "Nucleus.EOS.TransportSection.";
        /// <summary>
        /// The gap between a unit and the right edge of its field.
        /// </summary>
        private const float UnitPadding = 4f;
        /// <summary>
        /// The width of the foldout arrow, where a section's title starts.
        /// </summary>
        private const float FoldoutArrowWidth = 15f;
        /// <summary>
        /// The space above each group's header.
        /// </summary>
        private const float GroupSpacing = 6f;
        /// <summary>
        /// The width of the host ID row's Copy button.
        /// </summary>
        private const float CopyButtonWidth = 48f;
        /// <summary>
        /// How often, in seconds, the live rows are refreshed while playing.
        /// </summary>
        private const double RuntimeRefreshIntervalSeconds = 0.25d;
        /// <summary>
        /// The length of a Product User ID written as text: 32 hexadecimal digits.
        /// </summary>
        private const int ProductUserIdTextLength = 32;

        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));

            DrawLiveRows();

            serializedObject.Update();

            if (Application.isPlaying)
                EditorGUILayout.HelpBox("Settings were read when the transport was added, and Unity discards changes made while playing. Edit them in edit mode.", MessageType.None);

            using (new EditorGUI.DisabledScope(Application.isPlaying))
            {
                DrawConnectionGroup();
                DrawSessionGroup();
                DrawAdvancedSection();
            }

            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>
        /// Reads the live rows and starts the runtime refresh.
        /// </summary>
        private void OnEnable()
        {
            RefreshServerRow();

            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.update += OnRuntimeRefreshDue;
        }

        /// <summary>
        /// Stops the runtime refresh.
        /// </summary>
        private void OnDisable()
        {
            EditorApplication.update -= OnRuntimeRefreshDue;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        }

        /// <summary>
        /// Rebuilds the live rows as play mode starts or ends.
        /// </summary>
        /// <param name="playModeStateChange">The change.</param>
        private void OnPlayModeStateChanged(PlayModeStateChange playModeStateChange)
        {
            RefreshServerRow();
            Repaint();
        }

        /// <summary>
        /// Refreshes the live rows a few times a second while playing.
        /// </summary>
        /// <remarks>
        /// The login, the role, the paths and the queues change with no event this inspector can hear, so they are read on a clock, as any live readout is.
        /// Reading here rather than in <see cref="OnInspectorGUI"/> keeps the rows the same across one frame's layout and repaint passes.
        /// </remarks>
        private void OnRuntimeRefreshDue()
        {
            if (!Application.isPlaying || EditorApplication.timeSinceStartup < _nextRuntimeRefreshSeconds)
                return;

            _nextRuntimeRefreshSeconds = EditorApplication.timeSinceStartup + RuntimeRefreshIntervalSeconds;

            RefreshServerRow();
            Repaint();
        }

        /// <summary>
        /// Reads the live rows: this peer's Product User ID while its server runs, the link's path, the players' paths and the packet queues.
        /// </summary>
        /// <remarks>Read on the main thread, which ticks the EOS platform and runs the network loop in Unity.</remarks>
        private void RefreshServerRow()
        {
            _hostIdRowText = string.Empty;
            _connectionRowText = string.Empty;
            _playersRowText = string.Empty;
            _queuesRowText = string.Empty;

            if (!Application.isPlaying || target is not EosTransport { EosSockets: { CoreManager: { } } eosSockets })
                return;

            if (eosSockets.PlatformProvider is not { IsReady: true, LocalUserId: { } localUserId })
                return;

            TransportManager transportManager = eosSockets.CoreManager.TransportManager;

            if (eosSockets.TryGetPacketQueueInfo(out PacketQueueInfo packetQueueInfo))
                _queuesRowText = $"{packetQueueInfo.OutgoingPacketQueueCurrentSizeBytes} B out ({packetQueueInfo.OutgoingPacketQueueCurrentPacketCount}) · {packetQueueInfo.IncomingPacketQueueCurrentSizeBytes} B in ({packetQueueInfo.IncomingPacketQueueCurrentPacketCount})";

            if (!transportManager.IsServerStarted)
            {
                if (transportManager.TryGetLocalClientConnection(out Connection clientConnection) && eosSockets.TryGetNetworkConnectionType(clientConnection, out NetworkConnectionType clientNetworkConnectionType))
                    _connectionRowText = DescribeNetworkConnectionType(clientNetworkConnectionType);

                return;
            }

            if (!ReferenceEquals(localUserId, _localUserId))
            {
                _localUserId = localUserId;
                _localUserIdText = localUserId.ToString();
            }

            _hostIdRowText = _localUserIdText;

            uint directCount = 0;
            uint relayedCount = 0;

            // The host's own client never crosses EOS, so it reports no path and is left out of the counts.
            foreach (Connection connection in transportManager.ActiveConnections)
            {
                if (!eosSockets.TryGetNetworkConnectionType(connection, out NetworkConnectionType networkConnectionType))
                    continue;

                if (networkConnectionType is NetworkConnectionType.DirectConnection)
                    directCount++;
                else if (networkConnectionType is NetworkConnectionType.RelayedConnection)
                    relayedCount++;
            }

            _playersRowText = $"{directCount} direct · {relayedCount} relayed";
        }

        /// <summary>
        /// Draws the live rows read at the last runtime refresh, with a button on the host ID row that copies it.
        /// </summary>
        private void DrawLiveRows()
        {
            if (_hostIdRowText.Length > 0)
            {
                Rect rowRect = EditorGUILayout.GetControlRect();

                EditorGUI.LabelField(new Rect(rowRect.x, rowRect.y, rowRect.width - CopyButtonWidth - 4f, rowRect.height), new GUIContent("Host's ID", "The Product User ID players join this host by."), new GUIContent(_hostIdRowText, _hostIdRowText));

                if (GUI.Button(new Rect(rowRect.xMax - CopyButtonWidth, rowRect.y, CopyButtonWidth, rowRect.height), "Copy", EditorStyles.miniButton))
                    EditorGUIUtility.systemCopyBuffer = _hostIdRowText;
            }

            if (_connectionRowText.Length > 0)
                EditorGUILayout.LabelField("Connection to Host", _connectionRowText);

            if (_playersRowText.Length > 0)
                EditorGUILayout.LabelField("Players", _playersRowText);

            if (_queuesRowText.Length > 0)
                EditorGUILayout.LabelField("Packet Queues", _queuesRowText);
        }

        /// <summary>
        /// Draws the Connection group: the socket name, with an error while EOS would refuse it, the relay mode, and the host a client joins, with a warning while it is not shaped like a Product User ID.
        /// </summary>
        private void DrawConnectionGroup()
        {
            SerializedProperty socketNameSerializedProperty = serializedObject.FindProperty("_socketName");
            SerializedProperty relayControlSerializedProperty = serializedObject.FindProperty("_relayControl");

            DrawHeader("Connection");
            EditorGUILayout.PropertyField(socketNameSerializedProperty);

            if (!socketNameSerializedProperty.hasMultipleDifferentValues && !EosTransportSettings.IsValidSocketName(socketNameSerializedProperty.stringValue))
                EditorGUILayout.HelpBox($"The socket name must hold between 1 and {EosTransportSettings.MaximumSocketNameLength} letters and digits, or the transport cannot start.", MessageType.Error);

            EditorGUILayout.PropertyField(relayControlSerializedProperty);

            if (!relayControlSerializedProperty.hasMultipleDifferentValues && (RelayControl)relayControlSerializedProperty.intValue is not RelayControl.AllowRelays)
                EditorGUILayout.HelpBox("The host and its players must use the same relay mode: a peer that forces relays and one that disables them cannot connect.", MessageType.None);

            SerializedProperty hostUserIdTextSerializedProperty = serializedObject.FindProperty("_hostUserIdText");

            EditorGUILayout.PropertyField(hostUserIdTextSerializedProperty, new GUIContent("Host to Join", hostUserIdTextSerializedProperty.tooltip));

            if (!hostUserIdTextSerializedProperty.hasMultipleDifferentValues && !IsProductUserIdTextOrEmpty(hostUserIdTextSerializedProperty.stringValue))
                EditorGUILayout.HelpBox($"A Product User ID is {ProductUserIdTextLength} characters of 0 to 9 and a to f. A client cannot join with this one.", MessageType.Warning);

            EditorGUILayout.HelpBox("To join a host, enter its Product User ID above or set EosSockets.RemoteUserId in code. If both are set, the code value is used. The platform provider must be set in code before connecting.", MessageType.None);
        }

        /// <summary>
        /// Draws the Session group: how many players the server accepts.
        /// </summary>
        private void DrawSessionGroup()
        {
            DrawHeader("Session");
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_maximumConnections"));
        }

        /// <summary>
        /// Draws the collapsed Advanced section with the log level, the connecting timeout and the EOS packet queue limits.
        /// </summary>
        private void DrawAdvancedSection()
        {
            SerializedProperty connectingTimeoutSecondsSerializedProperty = serializedObject.FindProperty("_connectingTimeoutSeconds");
            SerializedProperty incomingPacketQueueMaximumBytesSerializedProperty = serializedObject.FindProperty("_incomingPacketQueueMaximumBytes");
            SerializedProperty outgoingPacketQueueMaximumBytesSerializedProperty = serializedObject.FindProperty("_outgoingPacketQueueMaximumBytes");
            SerializedProperty logLevelSerializedProperty = serializedObject.FindProperty("_logLevel");
            bool isMixed = connectingTimeoutSecondsSerializedProperty.hasMultipleDifferentValues || incomingPacketQueueMaximumBytesSerializedProperty.hasMultipleDifferentValues || outgoingPacketQueueMaximumBytesSerializedProperty.hasMultipleDifferentValues || logLevelSerializedProperty.hasMultipleDifferentValues;
            bool isQueueLimited = incomingPacketQueueMaximumBytesSerializedProperty.ulongValue is not EosTransportSettings.UnsetPacketQueueMaximumBytes || outgoingPacketQueueMaximumBytesSerializedProperty.ulongValue is not EosTransportSettings.UnsetPacketQueueMaximumBytes;
            string advancedSummary = isMixed ? "Mixed" : $"{connectingTimeoutSecondsSerializedProperty.intValue} s / {(isQueueLimited ? "queues limited" : "queues unlimited")} / logs {(logLevelSerializedProperty.enumValueIndex >= 0 ? logLevelSerializedProperty.enumDisplayNames[logLevelSerializedProperty.enumValueIndex] : "unset")}";

            EditorGUILayout.Space(GroupSpacing);

            if (!DrawSection("Advanced", advancedSummary, isExpandedByDefault: false))
                return;

            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.PropertyField(logLevelSerializedProperty);
                DrawPropertyFieldWithUnit(connectingTimeoutSecondsSerializedProperty, "Connecting Timeout", "s");
                DrawKilobyteField(incomingPacketQueueMaximumBytesSerializedProperty, "Incoming Queue Limit", "KB");
                DrawKilobyteField(outgoingPacketQueueMaximumBytesSerializedProperty, "Outgoing Queue Limit", "KB");
            }

            EditorGUILayout.HelpBox("A queue limit of 0 is unlimited. A reliable send that does not fit the outgoing queue closes that player's connection.", MessageType.None);
        }

        /// <summary>
        /// Checks whether text is empty or has the shape of a Product User ID, without calling into the native EOS library.
        /// </summary>
        /// <param name="productUserIdText">The text to check.</param>
        /// <returns><see langword="true"/> when the text, trimmed, is empty or is <see cref="ProductUserIdTextLength"/> hexadecimal digits.</returns>
        private static bool IsProductUserIdTextOrEmpty(string productUserIdText)
        {
            string trimmedText = productUserIdText.Trim();

            if (trimmedText.Length == 0)
                return true;

            if (trimmedText.Length != ProductUserIdTextLength)
                return false;

            foreach (char character in trimmedText)
            {
                if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Describes a link's path in a few words.
        /// </summary>
        /// <param name="networkConnectionType">The path.</param>
        /// <returns>The description.</returns>
        private static string DescribeNetworkConnectionType(NetworkConnectionType networkConnectionType)
        {
            return networkConnectionType switch
            {
                NetworkConnectionType.DirectConnection => "Direct",
                NetworkConnectionType.RelayedConnection => "Relayed through Epic",
                _ => "Not connected"
            };
        }

        /// <summary>
        /// Draws a group's header in bold.
        /// </summary>
        /// <param name="title">The group's name.</param>
        private static void DrawHeader(string title)
        {
            EditorGUILayout.Space(GroupSpacing);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        /// <summary>
        /// Draws a section's title as a bold foldout, with its summary in the value column while it is collapsed.
        /// </summary>
        /// <param name="title">The section's name, which also keys its stored state.</param>
        /// <param name="summary">A one-line reading of the section's values.</param>
        /// <param name="isExpandedByDefault">Whether the section starts expanded before anyone has toggled it.</param>
        /// <returns><see langword="true"/> when the section is expanded and its contents should be drawn.</returns>
        private static bool DrawSection(string title, string summary, bool isExpandedByDefault = true)
        {
            string sessionKey = $"{SectionExpandedSessionKeyPrefix}{title}";
            bool isExpanded = SessionState.GetBool(sessionKey, isExpandedByDefault);
            Rect rowRect = EditorGUILayout.GetControlRect();
            bool isNowExpanded = EditorGUI.Foldout(rowRect, isExpanded, GUIContent.none, toggleOnLabelClick: true);
            Rect titleRect = new(rowRect.x + FoldoutArrowWidth, rowRect.y, EditorGUIUtility.labelWidth - FoldoutArrowWidth, rowRect.height);

            EditorGUI.LabelField(titleRect, title, EditorStyles.boldLabel);

            if (!isNowExpanded)
                EditorGUI.LabelField(new Rect(rowRect.x + EditorGUIUtility.labelWidth + 2f, rowRect.y, rowRect.width - EditorGUIUtility.labelWidth - 2f, rowRect.height), summary, EditorStyles.miniLabel);

            if (isNowExpanded != isExpanded)
                SessionState.SetBool(sessionKey, isNowExpanded);

            return isNowExpanded;
        }

        /// <summary>
        /// Draws a property under its own label, with its unit at the right of the field.
        /// </summary>
        /// <param name="serializedProperty">The property to draw.</param>
        /// <param name="label">The label, used in place of the property's name.</param>
        /// <param name="unit">The unit, such as "s".</param>
        private static void DrawPropertyFieldWithUnit(SerializedProperty serializedProperty, string label, string unit)
        {
            Rect rowRect = EditorGUILayout.GetControlRect();

            EditorGUI.PropertyField(rowRect, serializedProperty, new GUIContent(label, serializedProperty.tooltip));
            DrawUnit(rowRect, unit);
        }

        /// <summary>
        /// Draws a byte count entered in kilobytes, with its unit at the right of the field.
        /// </summary>
        /// <param name="bytesSerializedProperty">The <see cref="ulong"/> property holding the count in bytes.</param>
        /// <param name="label">The label, used in place of the property's name.</param>
        /// <param name="unit">The unit, such as "KB".</param>
        private static void DrawKilobyteField(SerializedProperty bytesSerializedProperty, string label, string unit)
        {
            Rect rowRect = EditorGUILayout.GetControlRect();

            using (EditorGUI.PropertyScope propertyScope = new(rowRect, new GUIContent(label, bytesSerializedProperty.tooltip), bytesSerializedProperty))
            {
                EditorGUI.BeginChangeCheck();
                EditorGUI.showMixedValue = bytesSerializedProperty.hasMultipleDifferentValues;

                long kilobytes = EditorGUI.LongField(rowRect, propertyScope.content, (long)(bytesSerializedProperty.ulongValue / KilobyteBytes));

                EditorGUI.showMixedValue = false;

                if (EditorGUI.EndChangeCheck())
                    bytesSerializedProperty.ulongValue = (ulong)Math.Clamp(kilobytes, 0L, long.MaxValue / (long)KilobyteBytes) * KilobyteBytes;
            }

            DrawUnit(rowRect, unit);
        }

        /// <summary>
        /// Draws a unit at the right of a field already drawn in a row.
        /// </summary>
        /// <param name="rowRect">The row the field was drawn in.</param>
        /// <param name="unit">The unit.</param>
        private static void DrawUnit(Rect rowRect, string unit)
        {
            GUIContent unitGuiContent = new(unit);
            float unitWidth = EditorStyles.miniLabel.CalcSize(unitGuiContent).x;

            GUI.Label(new Rect(rowRect.xMax - unitWidth - UnitPadding, rowRect.y, unitWidth, rowRect.height), unitGuiContent, EditorStyles.miniLabel);
        }
    }
}
