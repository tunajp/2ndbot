using LibreMetaverse;
using System.Globalization;

namespace SecondBot.Client {
    public class TeleportCommand : Command {

        private string target;
        public TeleportCommand(MyClient mclient) {
            this.mclient = mclient;
            this.target = "";
        }
        public void setTarget(string target) {
            this.target = target;
        }
        public override void Execute(UUID fromUUID, string fromName, string message ,int type) {
            this.TryTeleport(this.target, fromUUID, type, CultureInfo.CurrentCulture);
        }

        internal bool TryTeleport(string destination, UUID fromUUID, int type, IFormatProvider? culture = null) {
            culture ??= CultureInfo.InvariantCulture;
            string[] tokens = destination.Split('/');
            if (tokens.Length != 4 || string.IsNullOrWhiteSpace(tokens[0])
                    || !float.TryParse(tokens[1], NumberStyles.Float, culture, out float x)
                    || !float.TryParse(tokens[2], NumberStyles.Float, culture, out float y)
                    || !float.TryParse(tokens[3], NumberStyles.Float, culture, out float z)
                    || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) {
                this.mclient.Say(fromUUID, "Usage: goto sim/x/y/z", 0, type);
                return false;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            bool success = this.mclient.Self.TeleportAsync(tokens[0], new Vector3(x, y, z), timeout.Token).GetAwaiter().GetResult();
            if (!success) this.mclient.Say(fromUUID, "Teleport failed: " + this.mclient.Self.TeleportMessage, 0, type);
            return success;
        }

    }
}