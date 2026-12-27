using Cove.Reporting.Writers;

namespace Cove.Reporting;

public static class ReportRenderer
{
    public static byte[] Render(ReportDocument document) => document.Metadata.Format switch
    {
        ReportFormats.Pdf => PdfReportWriter.Write(document),
        ReportFormats.Xlsx => XlsxReportWriter.Write(document),
        ReportFormats.Csv => CsvReportWriter.Write(document),
        ReportFormats.Json => JsonReportWriter.Write(document),
        _ => throw new ReportException("unsupported_format", 422, "The format is not supported."),
    };
}
