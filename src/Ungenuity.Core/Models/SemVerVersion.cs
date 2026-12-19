using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Ungenuity.Core.Models;

/// <summary>
/// Immutable Semantic Versioning 2.0.0 value type supporting parsing and precedence comparison.
/// </summary>
public sealed record SemVerVersion(int Major, int Minor, int Patch, string? PreRelease = null) : IComparable<SemVerVersion>
{
    public static bool TryParse(string? raw, [NotNullWhen(true)] out SemVerVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        int plusIndex = text.IndexOf('+');
        if (plusIndex >= 0)
        {
            text = text[..plusIndex];
        }

        string? preRelease = null;
        int dashIndex = text.IndexOf('-');
        if (dashIndex >= 0)
        {
            preRelease = text[(dashIndex + 1)..];
            if (string.IsNullOrWhiteSpace(preRelease))
            {
                return false;
            }

            string[] preIds = preRelease.Split('.');
            if (preIds.Any(string.IsNullOrWhiteSpace))
            {
                return false;
            }

            text = text[..dashIndex];
        }

        string[] coreParts = text.Split('.');
        if (coreParts.Length is < 2 or > 4)
        {
            return false;
        }

        int[] nums = new int[4];
        for (int i = 0; i < coreParts.Length; i++)
        {
            if (string.IsNullOrEmpty(coreParts[i]) ||
                !int.TryParse(coreParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                parsed < 0)
            {
                return false;
            }

            nums[i] = parsed;
        }

        version = new SemVerVersion(nums[0], nums[1], nums[2], preRelease);
        return true;
    }

    public int CompareTo(SemVerVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        int majorCmp = Major.CompareTo(other.Major);
        if (majorCmp != 0)
        {
            return majorCmp;
        }

        int minorCmp = Minor.CompareTo(other.Minor);
        if (minorCmp != 0)
        {
            return minorCmp;
        }

        int patchCmp = Patch.CompareTo(other.Patch);
        if (patchCmp != 0)
        {
            return patchCmp;
        }

        if (PreRelease is null && other.PreRelease is null)
        {
            return 0;
        }

        if (PreRelease is null)
        {
            return 1; // Stable release > pre-release
        }

        if (other.PreRelease is null)
        {
            return -1; // Pre-release < stable release
        }

        string[] leftIds = PreRelease.Split('.');
        string[] rightIds = other.PreRelease.Split('.');
        int minLen = Math.Min(leftIds.Length, rightIds.Length);

        for (int i = 0; i < minLen; i++)
        {
            string l = leftIds[i];
            string r = rightIds[i];
            bool lIsNum = int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out int lNum);
            bool rIsNum = int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out int rNum);

            if (lIsNum && rIsNum)
            {
                int numCmp = lNum.CompareTo(rNum);
                if (numCmp != 0)
                {
                    return numCmp;
                }
            }
            else if (lIsNum != rIsNum)
            {
                return lIsNum ? -1 : 1; // Numeric identifiers always have lower precedence than non-numeric
            }
            else
            {
                int strCmp = string.Compare(l, r, StringComparison.Ordinal);
                if (strCmp != 0)
                {
                    return strCmp;
                }
            }
        }

        return leftIds.Length.CompareTo(rightIds.Length);
    }

    public string ToNormalizedString() =>
        PreRelease is null
            ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}")
            : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}-{PreRelease}");

    public string ToDisplayTag() => $"v{ToNormalizedString()}";

    public override string ToString() => ToNormalizedString();
}
