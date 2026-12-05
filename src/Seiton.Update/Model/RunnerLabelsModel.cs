namespace Seiton.Update.Model;

internal sealed record RunnerLabelsModel(
    IReadOnlyList<string> StableLabels,
    IReadOnlyList<string> PreviewLabels,
    IReadOnlyList<DeprecatedRunnerLabel> DeprecatedLabels);

/// <summary>A hosted runner label that GitHub deprecated, the labels to use instead, and the announcement.</summary>
internal sealed record DeprecatedRunnerLabel(
    string Label,
    IReadOnlyList<string> Replacements,
    string ReferenceUrl);
