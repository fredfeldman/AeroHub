using AeroHub.Contracts;

namespace AeroHub.Core;

/// <summary>Takes in what other programs decode, as they decode it.</summary>
public interface ILiveDecoderInput
{
    /// <exception cref="InvalidOperationException">The batch is too large.</exception>
    Task<LiveDecoderBatchResult> AcceptAsync(LiveDecoderBatch batch, CancellationToken cancellationToken = default);
}
