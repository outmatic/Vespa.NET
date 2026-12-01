namespace Vespa.Models;

/// <summary>One document or checkpoint in a streamed JSONL visit.</summary>
public readonly record struct VisitJsonlEvent<T>(VespaDocument<T>? Document, VisitJsonlCheckpoint? Checkpoint) where T : class;

/// <summary>The server's progress after all documents preceding this checkpoint in the stream.</summary>
/// <param name="Continuation">The opaque resume token, or null once the visit completes.</param>
/// <param name="PercentFinished">Vespa's estimate of visit progress, if supplied.</param>
public readonly record struct VisitJsonlCheckpoint(string? Continuation, double? PercentFinished)
{
    /// <summary>Whether the visit has completed and has no further continuation.</summary>
    public bool IsComplete => Continuation is null;
}
