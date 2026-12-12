using UnityEngine;

namespace Nucleus.Integrations.EOS.Samples
{
    /// <summary>
    /// The few drawing helpers the sample panels share, so each panel's own code stays about Nucleus rather than layout.
    /// </summary>
    /// <remarks>
    /// Everything else a panel draws is a plain <see cref="GUILayout"/> call, which the panel's skin styles. A skin without the named
    /// styles used here draws each element in its plain form instead.
    /// </remarks>
    public static class SampleGUI
    {
        /// <summary>
        /// The skin style a panel's title draws with.
        /// </summary>
        private const string TitleStyleName = "Title";
        /// <summary>
        /// The skin style of the strip across a panel's top that holds its title.
        /// </summary>
        private const string PanelHeaderStyleName = "PanelHeader";
        /// <summary>
        /// The skin style of the area under a panel's header that holds everything else the panel draws.
        /// </summary>
        private const string PanelBodyStyleName = "PanelBody";
        /// <summary>
        /// The skin style of a panel's main action button.
        /// </summary>
        private const string PrimaryButtonStyleName = "ButtonPrimary";
        /// <summary>
        /// The skin style a section heading's text draws with.
        /// </summary>
        private const string SectionStyleName = "Section";
        /// <summary>
        /// The skin style of the rule drawn after a section heading.
        /// </summary>
        private const string DividerStyleName = "Divider";
        /// <summary>
        /// The skin style a row's or a field's label draws with, left aligned.
        /// </summary>
        private const string RowStyleName = "Row";
        /// <summary>
        /// The skin style a row's badge draws with.
        /// </summary>
        private const string BadgeStyleName = "Badge";
        /// <summary>
        /// The distance of a panel from the screen's top left corner, in pixels.
        /// </summary>
        private const float PanelInset = 10f;
        /// <summary>
        /// The height of a row holding a button or a text field, in pixels, so its label and avatar centre on the control.
        /// </summary>
        private const float ControlRowHeight = 38f;
        /// <summary>
        /// The height of a row without a control, in pixels.
        /// </summary>
        private const float PlainRowHeight = 30f;
        /// <summary>
        /// The side of an avatar drawn in a row, in pixels.
        /// </summary>
        private const float AvatarSize = 24f;
        /// <summary>
        /// The width of a field's label, in pixels.
        /// </summary>
        private const float FieldLabelWidth = 120f;
        /// <summary>
        /// The width of a row's button, in pixels.
        /// </summary>
        private const float RowButtonWidth = 90f;
        /// <summary>
        /// The screen density, in dots per inch, that a mobile panel draws at without scaling.
        /// </summary>
        private const float UnscaledDotsPerInch = 160f;

        /// <summary>
        /// Starts a panel at the screen's top left: sets the skin, opens the panel's box, draws its title in the header strip and
        /// opens the body under it. Close it with <see cref="EndPanel"/>.
        /// </summary>
        /// <remarks>On a mobile device the panel is scaled up for the screen's density, stays inside its safe area and never exceeds its width.</remarks>
        /// <param name="guiSkin">The skin the panel draws with, or <see langword="null"/> for Unity's default look.</param>
        /// <param name="width">The panel's width, in pixels.</param>
        /// <param name="title">The panel's title.</param>
        public static void BeginPanel(GUISkin guiSkin, float width, string title)
        {
            Rect safeArea = Application.isMobilePlatform ? Screen.safeArea : new(0f, 0f, Screen.width, Screen.height);
            float scale = Application.isMobilePlatform ? GetMobileScale(safeArea.width, width) : 1f;

            GUI.skin = guiSkin;
            // The safe area is measured from the screen's bottom, while GUI positions are measured from its top.
            GUI.matrix = Matrix4x4.TRS(new(safeArea.xMin, Screen.height - safeArea.yMax, 0f), Quaternion.identity, new(scale, scale, 1f));
            GUILayout.BeginArea(new(PanelInset, PanelInset, width, safeArea.height / scale - PanelInset * 2f));
            GUILayout.BeginVertical(GUI.skin.box);

            GUILayout.BeginHorizontal(GUI.skin.FindStyle(PanelHeaderStyleName) ?? GUIStyle.none);
            GUILayout.Label(title, GUI.skin.FindStyle(TitleStyleName) ?? GUI.skin.label);
            GUILayout.EndHorizontal();

            GUILayout.BeginVertical(GUI.skin.FindStyle(PanelBodyStyleName) ?? GUIStyle.none);
        }

        /// <summary>
        /// Closes the panel <see cref="BeginPanel"/> opened.
        /// </summary>
        public static void EndPanel()
        {
            GUILayout.EndVertical();
            GUILayout.EndVertical();
            GUILayout.EndArea();
            GUI.matrix = Matrix4x4.identity;
        }

        /// <summary>
        /// Draws a panel's main action as a button that stands out from the others.
        /// </summary>
        /// <param name="text">The button's text.</param>
        /// <returns><see langword="true"/> when the button was clicked this pass.</returns>
        public static bool PrimaryButton(string text) => GUILayout.Button(text, GUI.skin.FindStyle(PrimaryButtonStyleName) ?? GUI.skin.button);

        /// <summary>
        /// Draws a section heading followed by a rule to the panel's edge.
        /// </summary>
        /// <param name="heading">The heading's text.</param>
        public static void Section(string heading)
        {
            GUIStyle dividerStyle = GUI.skin.FindStyle(DividerStyleName);
            GUILayout.BeginHorizontal();
            GUILayout.Label(heading, GUI.skin.FindStyle(SectionStyleName) ?? GUI.skin.label);

            if (dividerStyle is not null)
                GUILayout.Box(GUIContent.none, dividerStyle);

            GUILayout.EndHorizontal();
        }

        /// <summary>
        /// Draws a text field with its label beside it.
        /// </summary>
        /// <param name="label">The label.</param>
        /// <param name="text">The field's current text.</param>
        /// <returns>The field's text after this pass.</returns>
        public static string Field(string label, string text)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUI.skin.FindStyle(RowStyleName) ?? GUI.skin.label, GUILayout.Width(FieldLabelWidth), GUILayout.Height(ControlRowHeight));
            string editedText = GUILayout.TextField(text);
            GUILayout.EndHorizontal();

            return editedText;
        }

        /// <summary>
        /// Draws one row of a player list: an avatar, a name, and on the right either a badge or a button.
        /// </summary>
        /// <param name="avatar">The player's avatar, or <see langword="null"/> to leave its place empty while it loads.</param>
        /// <param name="name">The player's name.</param>
        /// <param name="badge">A short tag drawn on the right, such as HOST, or <see langword="null"/> for none.</param>
        /// <param name="buttonText">The text of a button drawn on the right, or <see langword="null"/> for none.</param>
        /// <returns><see langword="true"/> when the row's button was clicked this pass.</returns>
        public static bool PlayerRow(Texture avatar, string name, string badge = null, string buttonText = null)
        {
            float rowHeight = buttonText is null ? PlainRowHeight : ControlRowHeight;
            GUIStyle rowStyle = GUI.skin.FindStyle(RowStyleName) ?? GUI.skin.label;
            RectOffset nameMargin = rowStyle.margin;
            GUILayout.BeginHorizontal();

            // The avatar sits in a column as tall as the name with its margins, centred by the space either side of it, so the two
            // share a centre line.
            GUILayout.BeginVertical(GUILayout.Width(AvatarSize), GUILayout.Height(rowHeight + nameMargin.top + nameMargin.bottom));
            GUILayout.Space(nameMargin.top);
            GUILayout.FlexibleSpace();

            if (avatar != null)
                GUILayout.Box(avatar, GUIStyle.none, GUILayout.Width(AvatarSize), GUILayout.Height(AvatarSize));
            else
                GUILayout.Space(AvatarSize);

            GUILayout.FlexibleSpace();
            GUILayout.Space(nameMargin.bottom);
            GUILayout.EndVertical();

            GUILayout.Label(name, rowStyle, GUILayout.Height(rowHeight));
            GUILayout.FlexibleSpace();

            if (badge is not null)
            {
                // The badge keeps its own height and is centred on the name the same way the avatar is, so a skin can give it a
                // background without stretching it to the row.
                GUILayout.BeginVertical(GUILayout.Height(rowHeight + nameMargin.top + nameMargin.bottom));
                GUILayout.FlexibleSpace();
                GUILayout.Label(badge, GUI.skin.FindStyle(BadgeStyleName) ?? GUI.skin.label);
                GUILayout.FlexibleSpace();
                GUILayout.EndVertical();
            }

            bool isClicked = buttonText is not null && GUILayout.Button(buttonText, GUILayout.Width(RowButtonWidth));
            GUILayout.EndHorizontal();

            return isClicked;
        }

        /// <summary>
        /// Computes how much to scale a panel on a mobile screen.
        /// </summary>
        /// <param name="availableWidth">The width the panel and its insets can fill, in screen pixels.</param>
        /// <param name="panelWidth">The panel's unscaled width.</param>
        /// <returns>The scale for the screen's density, capped so the panel fits the width. A screen that does not report its density fills the width.</returns>
        private static float GetMobileScale(float availableWidth, float panelWidth)
        {
            float widthScale = availableWidth / (panelWidth + PanelInset * 2f);

            return Screen.dpi > 0f ? Mathf.Min(Screen.dpi / UnscaledDotsPerInch, widthScale) : widthScale;
        }
    }
}
