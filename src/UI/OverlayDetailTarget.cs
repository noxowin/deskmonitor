using System;

namespace deskmonitor
{
    internal readonly struct OverlayDetailTarget : IEquatable<OverlayDetailTarget>
    {
        public static readonly OverlayDetailTarget None = new OverlayDetailTarget(-1);

        public OverlayDetailTarget(int slot, string deviceId = null, bool isOverflow = false)
        {
            Slot = slot;
            DeviceId = deviceId;
            IsOverflow = isOverflow;
        }

        public int Slot { get; }
        public string DeviceId { get; }
        public bool IsOverflow { get; }

        public bool Equals(OverlayDetailTarget other) => Slot == other.Slot && IsOverflow == other.IsOverflow
            && StringComparer.OrdinalIgnoreCase.Equals(DeviceId, other.DeviceId);

        public override bool Equals(object obj) => obj is OverlayDetailTarget other && Equals(other);
        public override int GetHashCode() => (Slot * 397)
            ^ (DeviceId == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(DeviceId)) ^ IsOverflow.GetHashCode();
    }

    // Its identity distinguishes successive openings of the same target.
    internal sealed class OverlayDetailSelection
    {
        public OverlayDetailSelection(OverlayDetailTarget target) => Target = target;
        public OverlayDetailTarget Target { get; }
    }
}
