namespace Noqaro.Controls.Editor;

/// <summary>
/// Composable editor extension attached to an <see cref="EditorView"/> via <see cref="EditorView.InstallFeature"/>.
/// </summary>
public interface IEditorFeature
{
    void Attach(EditorView editor);
    void Detach();
}
