using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashIdentityMatch
{
    public ClashResultRecord Current { get; set; }
    public bool IsAmbiguous { get; set; }
    public string Method { get; set; } = "";
    public string Reason { get; set; } = "";
}

public static class ClashIdentityMatcher
{
    public static ClashIdentityMatch Match(ClashResultRecord previous, IEnumerable<ClashResultRecord> currentResults,
        double pointToleranceMillimeters = 1)
    {
        if (previous == null) throw new ArgumentNullException(nameof(previous));
        if (!HasRevisionIdentity(previous)) return new ClashIdentityMatch { Reason = "Исходная запись не имеет проверенной Revit/Navisworks identity; index path между ревизиями не используется." };
        var current = (currentResults ?? Enumerable.Empty<ClashResultRecord>()).Where(HasRevisionIdentity).ToList();
        if (!string.IsNullOrWhiteSpace(previous.NativeGuid))
        {
            var native = current.Where(item => item.TestId == previous.TestId && item.NativeGuid == previous.NativeGuid && SamePoint(previous.Point, item.Point, pointToleranceMillimeters)).Take(2).ToList();
            if (native.Count == 1) return new ClashIdentityMatch { Current = native[0], Method = "NativeGuid" };
            if (native.Count > 1) return Ambiguous("NativeGuid повторяется внутри стабильного теста.");
        }
        var pair = previous.NormalizedPairKey();
        var candidates = current.Where(item => item.TestId == previous.TestId && item.NormalizedPairKey() == pair)
            .Where(item => SamePoint(previous.Point, item.Point, pointToleranceMillimeters)).Take(2).ToList();
        if (candidates.Count == 1) return new ClashIdentityMatch { Current = candidates[0], Method = "CanonicalPairAndPoint" };
        if (candidates.Count > 1) return Ambiguous("Несколько текущих точек соответствуют одной исходной проблеме; автоматическое наследование запрещено.");
        return new ClashIdentityMatch { Reason = "Однозначное пространственное соответствие не найдено." };
    }

    public static bool HasRevisionIdentity(ClashResultRecord result) => HasRevisionIdentity(result?.ElementA) && HasRevisionIdentity(result?.ElementB);

    private static bool HasRevisionIdentity(ClashElementIdentity identity)
    {
        if (identity == null || string.IsNullOrWhiteSpace(identity.ModelId)) return false;
        return !string.IsNullOrWhiteSpace(identity.UniqueId) ||
            !string.IsNullOrWhiteSpace(identity.StableItemGuid) && identity.StableItemGuid != Guid.Empty.ToString();
    }

    public static bool SamePoint(ClashPointMeters left, ClashPointMeters right, double toleranceMillimeters)
    {
        if (left == null || right == null) return false;
        return left.DistanceTo(right) * 1000 <= toleranceMillimeters;
    }

    private static ClashIdentityMatch Ambiguous(string reason) => new ClashIdentityMatch { IsAmbiguous = true, Reason = reason };
}
