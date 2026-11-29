using Seiton.Update.Parsers;

namespace Seiton.Update.Tests;

public sealed class GitHubDocsRunnerLabelsMarkdownParserTests
{
    [Test]
    public async Task ParseSupportedRunnerLabels_ExtractsHostedLabelsAndPreviewFlags()
    {
        var markdown = """
            ## Supported runners and hardware resources

            <table>
              <tbody>
                <tr>
                  <td><code><a href="x">ubuntu-latest</a></code>, <code><a href="x">ubuntu-24.04</a></code></td>
                </tr>
                <tr>
                  <td><code><a href="x">windows-2025-vs2026</a></code> (public preview)</td>
                </tr>
                <tr>
                  <td><code><a href="x">macos-15</a></code></td>
                </tr>
              </tbody>
            </table>

            ## Administrative privileges
            """;

        var parser = new GitHubDocsRunnerLabelsMarkdownParser();
        var labels = parser.ParseSupportedRunnerLabels(markdown);

        await Assert.That(labels.Any(x => x.Label == "ubuntu-latest" && !x.IsPreview)).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "ubuntu-24.04" && !x.IsPreview)).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "windows-2025-vs2026" && x.IsPreview)).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "macos-15" && !x.IsPreview)).IsTrue();
    }

    [Test]
    public async Task ParseSupportedRunnerLabels_ExtractsUbuntu2604PreviewLabels()
    {
        var markdown = """
            ## Supported runners and hardware resources

            <table>
              <tbody>
                <tr>
                  <td><code><a href="x">ubuntu-26.04</a></code> (Public preview)</td>
                </tr>
                <tr>
                  <td><code><a href="x">ubuntu-26.04-arm</a></code> (Public preview)</td>
                </tr>
              </tbody>
            </table>

            ## Administrative privileges
            """;

        var parser = new GitHubDocsRunnerLabelsMarkdownParser();
        var labels = parser.ParseSupportedRunnerLabels(markdown);

        await Assert.That(labels.Any(x => x.Label == "ubuntu-26.04" && x.IsPreview)).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "ubuntu-26.04-arm" && x.IsPreview)).IsTrue();
    }

    [Test]
    public async Task ParseSupportedRunnerLabels_ExtractsXcodeLabels()
    {
        var markdown = """
            ## Supported runners and hardware resources

            <table>
              <tbody>
                <tr>
                  <td><code><a href="x">macos-26</a></code>, <code><a href="x">xcode-27</a></code></td>
                </tr>
                <tr>
                  <td><code><a href="x">xcode-28</a></code> (Public preview)</td>
                </tr>
              </tbody>
            </table>

            ## Administrative privileges
            """;

        var parser = new GitHubDocsRunnerLabelsMarkdownParser();
        var labels = parser.ParseSupportedRunnerLabels(markdown);

        await Assert.That(labels.Any(x => x.Label == "xcode-27" && !x.IsPreview)).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "xcode-28" && x.IsPreview)).IsTrue();
    }

    [Test]
    public async Task ParseLargerRunnerLabels_ExtractsXcodeLargerLabels()
    {
        var markdown = """
            ## Available macOS larger runners and labels

            | Runner Size | Architecture | Processor (CPU) | Memory (RAM) | Storage (SSD) | Workflow label |
            | ----------- | ------------ | --------------- | ------------ | ------------- | -------------- |
            | Large       | Intel        | 12              | 30 GB        | 14 GB         | <code>macos-latest-large</code>, <code>macos-15-large</code> (latest) |
            | XLarge      | arm64 (M2)   | 5               | 14 GB        | 14 GB         | <code>macos-latest-xlarge</code>, <code>xcode-27-xlarge</code> |

            ## Networking
            """;

        var parser = new GitHubDocsRunnerLabelsMarkdownParser();
        var labels = parser.ParseLargerRunnerLabels(markdown);

        await Assert.That(labels.Any(x => x.Label == "xcode-27-xlarge" && !x.IsPreview)).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "macos-15-large")).IsTrue();
    }

    [Test]
    public async Task ParseLargerRunnerLabels_PlainTextXcodeLabels_RequireLargeSuffix()
    {
        var markdown = """
            ## Available macOS larger runners and labels

            | Runner Size | Workflow label |
            | ----------- | -------------- |
            | XLarge      | macos-26-xlarge, xcode-27-xlarge, xcode-27 |

            ## Networking
            """;

        var parser = new GitHubDocsRunnerLabelsMarkdownParser();
        var labels = parser.ParseLargerRunnerLabels(markdown);

        await Assert.That(labels.Any(x => x.Label == "xcode-27-xlarge")).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "macos-26-xlarge")).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "xcode-27")).IsFalse();
    }

    [Test]
    public async Task ParseSupportedRunnerLabels_IgnoresNonHostedLabels()
    {
        var markdown = """
            ## Supported runners and hardware resources

            <code><a href="x">self-hosted</a></code>
            <code><a href="x">my-custom-runner</a></code>
            <code><a href="x">xcodebuild</a></code>
            <code><a href="x">ubuntu-22.04</a></code>

            ## Administrative privileges
            """;

        var parser = new GitHubDocsRunnerLabelsMarkdownParser();
        var labels = parser.ParseSupportedRunnerLabels(markdown);

        await Assert.That(labels.Any(x => x.Label == "ubuntu-22.04")).IsTrue();
        await Assert.That(labels.Any(x => x.Label == "self-hosted")).IsFalse();
        await Assert.That(labels.Any(x => x.Label == "my-custom-runner")).IsFalse();
        await Assert.That(labels.Any(x => x.Label == "xcodebuild")).IsFalse();
    }
}
