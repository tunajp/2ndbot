using System.Text.Json;

namespace SecondBot.Client {
    internal sealed record IntentSelection(IntentCandidate? Candidate, string Source);

    internal static class IntentSelector {
        internal static async Task<IntentSelection> SelectAsync(IntentCandidate? tag, bool useDecision,
                Func<CancellationToken, Task<IntentCandidate?>> decide, CancellationToken cancellationToken) {
            if (!useDecision) return new IntentSelection(tag, "tag");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try {
                return new IntentSelection(await decide(timeout.Token).WaitAsync(timeout.Token), "decision");
            } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
                Console.WriteLine("intent-decision: unavailable reason=timeout");
            } catch (Exception ex) when (ex is HttpRequestException or JsonException or FormatException
                    or KeyNotFoundException or InvalidOperationException) {
                Console.WriteLine("intent-decision: unavailable reason=" + ex.GetType().Name);
            }
            return new IntentSelection(tag, "fallback");
        }
    }
}
