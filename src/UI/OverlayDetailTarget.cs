using System;

namespace deskmonitor
{
    internal readonly struct OverlayDetailTarget : IEquatable<OverlayDetailTarget>
    {
        public static readonly OverlayDetailTarget None = new OverlayDetailTarget(-1);

        public OverlayDetailTarget(int slot, string itemId = null, bool isOverflow = false)
        {
            Slot = slot;
            ItemId = itemId;
            IsOverflow = isOverflow;
        }

        public int Slot { get; }
        public string ItemId { get; }
        public bool IsOverflow { get; }

        public bool Equals(OverlayDetailTarget other) => Slot == other.Slot && IsOverflow == other.IsOverflow
            && StringComparer.OrdinalIgnoreCase.Equals(ItemId, other.ItemId);

        public override bool Equals(object obj) => obj is OverlayDetailTarget other && Equals(other);
        public override int GetHashCode() => (Slot * 397)
            ^ (ItemId == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(ItemId)) ^ IsOverflow.GetHashCode();
    }

    // Its identity distinguishes successive openings of the same target.
    internal sealed class OverlayDetailSelection
    {
        public OverlayDetailSelection(OverlayDetailTarget target) => Target = target;
        public OverlayDetailTarget Target { get; }
    }
}
