using LibreMetaverse;

namespace SecondBot.Client {
    internal static class OwnerIdentity {
        internal static bool Matches(UUID sender, string? senderName, string? ownerName,
                UUID? ownerUuid, bool diagnostic = false) {
            if (ownerUuid.HasValue) {
                bool matched = sender != UUID.Zero && sender == ownerUuid.Value;
                if (diagnostic) Console.WriteLine("security: owner-id method=uuid matched=" + matched.ToString().ToLowerInvariant());
                return matched;
            }
            return MyApplication.IsOwnerName(senderName, ownerName);
        }
    }
}
