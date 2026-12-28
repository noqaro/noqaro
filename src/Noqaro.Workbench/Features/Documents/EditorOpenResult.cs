using Noqaro.Extensibility;

namespace Noqaro.Workbench.Documents;

public sealed record EditorOpened(DocumentId DocumentId);
public sealed record EditorOpenRejected(DocumentContentRejection Reason);
public sealed record EditorOpenOccupied(string Message);
public union EditorOpenResult(EditorOpened, EditorOpenRejected, EditorOpenOccupied);

public static class EditorOpenHelper
{
    public static async Task<EditorOpenResult> OpenAsync(
        EditorDescriptor descriptor,
        IDocuments documents,
        IEditors editors,
        ResourceUri resource,
        CancellationToken ct = default)
    {
        var result = await documents.OpenAsync(descriptor.ModelId, resource, ct);
        if (result.Value is DocumentOpenRejected rejected)
            return new EditorOpenRejected(rejected.Reason);
        if (result.Value is DocumentOpenOccupied occupied)
            return new EditorOpenOccupied(occupied.Message);

        var opened = (DocumentOpened<IDocument>)result.Value;
        try
        {
            var showResult = await editors.ShowAsync(opened.Id, descriptor.EditorId);
            if (showResult.Value is EditorShowRejected showRejected)
            {
                await documents.CloseAsync(opened.Id);
                return new EditorOpenOccupied(showRejected.Reason);
            }

            return new EditorOpened(opened.Id);
        }
        catch
        {
            try
            {
                await documents.CloseAsync(opened.Id);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }
    }
}
