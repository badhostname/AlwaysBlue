// AlwaysBlue.Core: a run that starts at a stage (RunOptions.StartAt) has no Discover to fill the context, so the
// version and what the earlier stages recorded come from the state store, each checked against the disk before the
// requested stage trusts it: the download is hashed again, the bundle must still be a bundle.
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public static class RecordedVersionLoader
{
    /// <summary>
    /// Fills <paramref name="ctx"/> as Discover (and Acquire, Prepare, Package, as far as <paramref name="startAt"/>
    /// needs) would have: Candidate and VersionState from the recorded version, Artifact from the verified download,
    /// BundlePath from the prepared bundle, IntunewinPath from the package. Throws a validation error when the state
    /// has no such version or a stage's result is missing, an integrity error when the download no longer matches.
    /// </summary>
    public static void Load(AppRunContext ctx, string startAt, string? version)
    {
        var e = ctx.Entry;
        var state = ctx.State;
        version ??= state.CurrentVersion
            ?? throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationCatalog, $"{e.Name} has no current version to start from: run it from Discover first");
        if (!state.Versions.TryGetValue(version, out var vs))
            throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationCatalog,
                $"{e.Name}: version '{version}' is not in the state{(state.Versions.Count == 0 ? "" : $"; known: {string.Join(", ", state.Versions.Keys)}")}");
        if (string.Equals(startAt, StageNames.Acquire, StringComparison.OrdinalIgnoreCase) && Sources.SourceKinds.Downloads(e.Source.Provider) && string.IsNullOrWhiteSpace(vs.Uri))
            throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationCatalog, $"{e.Name} {version}: the state has no download address for it; run it from Discover");

        ctx.VersionState = vs;
        ctx.Candidate = new VersionCandidate
        {
            Version = vs.Version, Uri = vs.Uri ?? "", Filename = vs.Filename, Sha256 = vs.Sha256, Size = vs.Size, Provider = e.Source.Provider.ToString(),
            DiscoveredAt = vs.DiscoveredUtc,
        };
        var at = Array.IndexOf(StageNames.Order, startAt);
        ctx.Log.Info($"{e.Name}: starting at {startAt} with the recorded version {version}", "Run");
        if (!Sources.SourceKinds.Downloads(e.Source.Provider)) return;

        if (at > Array.IndexOf(StageNames.Order, StageNames.Acquire))
        {
            if (vs.DownloadPath is null || !File.Exists(vs.DownloadPath))
                throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationCatalog, $"{e.Name} {version}: the verified download is not on disk ({vs.DownloadPath ?? "none recorded"}); start at Acquire to fetch it again");
            if (vs.Sha256 is null)
                throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationCatalog, $"{e.Name} {version}: the state has no hash for the download; start at Acquire to prove it");
            var hash = DownloadChecker.Sha256Async(vs.DownloadPath, CancellationToken.None).GetAwaiter().GetResult();
            if (!string.Equals(hash, vs.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new AlwaysBlueException(ErrorClass.Integrity, ErrorCodes.IntegritySha256, $"{e.Name} {version}: {vs.DownloadPath} no longer matches the recorded hash ({hash} now, {vs.Sha256} recorded); start at Acquire to fetch and prove it again");
            ctx.Artifact = new DownloadArtifact { Path = vs.DownloadPath, Sha256 = vs.Sha256, Size = new FileInfo(vs.DownloadPath).Length, Signer = vs.Signer, SignerThumbprint = vs.SignerThumbprint, ProductCode = vs.ProductCode };
        }
        if (at > Array.IndexOf(StageNames.Order, StageNames.Prepare))
        {
            if (vs.BundlePath is null || !PrepareStage.IsBundle(vs.BundlePath))
                throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationBundle, $"{e.Name} {version}: no prepared bundle on disk ({vs.BundlePath ?? "none recorded"}); start at Prepare to build it");
            ctx.BundlePath = vs.BundlePath;
            ctx.PreviousBundlePath = PrepareStage.FindPreviousBundle(state, version, ctx.BundlesPath);
        }
        if (at > Array.IndexOf(StageNames.Order, StageNames.Package) && vs.IntunewinPath is not null && File.Exists(vs.IntunewinPath))
            ctx.IntunewinPath = vs.IntunewinPath;
    }
}
