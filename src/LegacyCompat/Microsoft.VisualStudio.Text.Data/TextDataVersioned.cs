using System;
using System.Globalization;

namespace Microsoft.VisualStudio.Text
{
    public struct VersionedPosition : IEquatable<VersionedPosition>
    {
        public readonly ITextImageVersion Version;
        public readonly int Position;
        public static readonly VersionedPosition Invalid = default;
        public VersionedPosition(ITextImageVersion version, int position)
        {
            Version = version ?? throw new ArgumentNullException(nameof(version));
            if (position < 0 || position > version.Length)
                throw new ArgumentOutOfRangeException(nameof(position));
            Position = position;
        }
        public static implicit operator int(VersionedPosition position) => position.Position;
        public VersionedPosition TranslateTo(ITextImageVersion other, PointTrackingMode mode)
        {
            if (other is null) throw new ArgumentNullException(nameof(other));
            return new VersionedPosition(other, other.TrackTo(this, mode));
        }
        public override int GetHashCode() => Version is not null ? Position ^ Version.GetHashCode() : 0;
        public override bool Equals(object? obj) => obj is VersionedPosition other && Equals(other);
        public bool Equals(VersionedPosition other) => ReferenceEquals(other.Version, Version) && other.Position == Position;
        public static bool operator ==(VersionedPosition left, VersionedPosition right) => left.Equals(right);
        public static bool operator !=(VersionedPosition left, VersionedPosition right) => !left.Equals(right);
        public override string ToString() => Version is null ? "Invalid" : string.Format(CultureInfo.CurrentCulture, "v{0}_{1}", Version.VersionNumber, Position);
    }

    public struct VersionedSpan : IEquatable<VersionedSpan>
    {
        public readonly ITextImageVersion Version;
        public readonly Span Span;
        public static readonly VersionedSpan Invalid = default;
        public VersionedSpan(ITextImageVersion version, Span span)
        {
            Version = version ?? throw new ArgumentNullException(nameof(version));
            if (span.End > version.Length)
                throw new ArgumentOutOfRangeException(nameof(span));
            Span = span;
        }
        public static implicit operator Span(VersionedSpan span) => span.Span;
        public VersionedSpan TranslateTo(ITextImageVersion other, SpanTrackingMode mode)
        {
            if (other is null) throw new ArgumentNullException(nameof(other));
            return new VersionedSpan(other, other.TrackTo(this, mode));
        }
        public override int GetHashCode() => Version is not null ? Span.GetHashCode() ^ Version.GetHashCode() : 0;
        public override bool Equals(object? obj) => obj is VersionedSpan other && Equals(other);
        public bool Equals(VersionedSpan other) => ReferenceEquals(other.Version, Version) && other.Span == Span;
        public static bool operator ==(VersionedSpan left, VersionedSpan right) => left.Equals(right);
        public static bool operator !=(VersionedSpan left, VersionedSpan right) => !left.Equals(right);
        public override string ToString() => Version is null ? "Invalid" : string.Format(CultureInfo.CurrentCulture, "v{0}_{1}", Version.VersionNumber, Span);
    }
}
