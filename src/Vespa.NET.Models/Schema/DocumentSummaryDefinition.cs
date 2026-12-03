namespace Vespa.Models.Schema;

internal sealed record DocumentSummaryDefinition(
    string Name, string? Inherits, IReadOnlyList<string> Fields, bool OmitSummaryFeatures = false);
