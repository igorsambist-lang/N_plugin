using System;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashAnalysisRunFailure
{
    public static void Save(ClashAnalysisStore store, ClashAnalysisSnapshot snapshot, ClashAnalysisState state, string error)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));
        if (snapshot?.Manifest == null) throw new ArgumentNullException(nameof(snapshot));
        if (state != ClashAnalysisState.Cancelled && state != ClashAnalysisState.Failed) throw new ArgumentOutOfRangeException(nameof(state));
        snapshot.Manifest.State = state;
        snapshot.Manifest.LastError = error ?? "";
        snapshot.Manifest.PublicationAllowed = false;
        snapshot.Manifest.UpdatedAtUtc = DateTime.UtcNow;
        store.Save(snapshot);
    }
}
