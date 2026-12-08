using System.Globalization;

namespace LavHub;

public enum ReleaseAction { Install, Update, Current, NewerInstalled, Unknown }

public static class ReleaseDecision
{
    public static ReleaseAction Get(string? installed, string available)
    {
        if (installed is null) return ReleaseAction.Install;
        if (string.Equals(installed, available, StringComparison.OrdinalIgnoreCase)) return ReleaseAction.Current;
        if (!TryVersion(installed, out var local) || !TryVersion(available, out var remote)) return ReleaseAction.Unknown;
        int order = local.CompareTo(remote);
        return order == 0 ? ReleaseAction.Current : order < 0 ? ReleaseAction.Update : ReleaseAction.NewerInstalled;
    }

    private static bool TryVersion(string tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (tag.StartsWith('v') || tag.StartsWith('V')) tag = tag[1..];
        var parts = tag.Split('.');
        if (parts.Length is < 1 or > 4) return false;
        var values = new int[4];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
        version = new Version(values[0], values[1], values[2], values[3]);
        return true;
    }
}
