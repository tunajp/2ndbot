namespace _2ndbot.Commands {
    internal sealed class VoiceReply {
        private readonly SemaphoreSlim busy = new SemaphoreSlim(1, 1);
        private readonly TimeProvider clock;
        private long? lastAttempt;

        public VoiceReply(TimeProvider? clock = null) {
            this.clock = clock ?? TimeProvider.System;
        }

        public async Task HandleAsync(string text, bool addressed, bool allMode, bool enabled,
            Func<string, bool, CancellationToken, Task> reply, CancellationToken token) {
            if (string.IsNullOrWhiteSpace(text) || !enabled || (!addressed && !allMode) ||
                token.IsCancellationRequested || !busy.Wait(0)) return;
            bool attempted = false;
            try {
                if (lastAttempt.HasValue && clock.GetElapsedTime(lastAttempt.Value) < TimeSpan.FromSeconds(20)) return;
                token.ThrowIfCancellationRequested();
                lastAttempt = clock.GetTimestamp();
                attempted = true;
                await reply(text, !addressed, token);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            } catch (Exception ex) {
                Console.WriteLine("voice: reply failed: " + ex.GetType().Name);
            } finally {
                if (attempted) lastAttempt = clock.GetTimestamp();
                busy.Release();
            }
        }
    }
}
