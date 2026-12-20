namespace _2ndbot.Commands {
    internal sealed class VoiceReply {
        private readonly SemaphoreSlim busy = new SemaphoreSlim(1, 1);
        private readonly TimeProvider clock;
        private long? lastAttempt;

        public VoiceReply(TimeProvider? clock = null) {
            this.clock = clock ?? TimeProvider.System;
        }

        public async Task HandleAsync(string text, bool addressed, bool allMode, bool enabled,
            Func<string, bool, CancellationToken, Task> reply, CancellationToken token, bool? decisionShouldReply = null) {
            if (token.IsCancellationRequested) {
                Console.WriteLine("voice: reply cancelled");
                return;
            }
            if (decisionShouldReply == false) {
                Console.WriteLine("voice: reply skipped by decision");
                return;
            }
            if (string.IsNullOrWhiteSpace(text) || !enabled || (!addressed && !allMode)) {
                Console.WriteLine("voice: reply unavailable (" +
                    (string.IsNullOrWhiteSpace(text) ? "empty transcript" : !enabled ? "no API key" : "not addressed") + ")");
                return;
            }
            if (!busy.Wait(0)) {
                Console.WriteLine("voice: reply unavailable (busy)");
                return;
            }
            bool attempted = false;
            try {
                if (lastAttempt.HasValue && clock.GetElapsedTime(lastAttempt.Value) < TimeSpan.FromSeconds(20)) {
                    Console.WriteLine("voice: reply unavailable (cooldown)");
                    return;
                }
                token.ThrowIfCancellationRequested();
                lastAttempt = clock.GetTimestamp();
                attempted = true;
                Console.WriteLine("voice: reply starting (addressed=" + addressed + ")");
                await reply(text, !addressed, token);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                Console.WriteLine("voice: reply cancelled");
            } catch (Exception ex) {
                Console.WriteLine("voice: reply failed: " + ex.GetType().Name);
            } finally {
                if (attempted) lastAttempt = clock.GetTimestamp();
                busy.Release();
            }
        }
    }
}
