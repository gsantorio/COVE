namespace Cove.Api.Assistant;

/// <summary>
/// What COVE AI knows of the product itself: every page, where it is, and who may use it. The text is product-guide.md beside this
/// file. It is ours and the same for everyone, so it stands in the instructions. Nothing a scan or a person put into COVE belongs in it.
/// A test of the console fails when a page of its menu is not in the text.
/// </summary>
public static class ProductGuide
{
    public const int MaxLength = 6_000;

    public static string Text { get; } = Read();

    private static string Read()
    {
        using var stream = typeof(ProductGuide).Assembly.GetManifestResourceStream("Cove.Assistant.product-guide.md") ?? throw new InvalidOperationException("The product guide is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
}
