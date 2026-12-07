namespace Seiton.Playground.Tests;

/// <summary>
/// Browser tests for v2 Share URL restore (YAML + config + file path).
/// Uses <see cref="PlaygroundUiBrowserSession"/> (same gate/teardown as layout UI tests).
/// </summary>
[NotInParallel(PlaygroundUiTestHost.ParallelLockKey)]
public sealed class PlaygroundShareRestoreUiTests
{
    private const string ShareYaml = """
        on: push
        jobs:
          ci:
            runs-on: ubuntu-latest
        """;

    private const string ShareConfig = """
        rules:
          job-timeout-minutes-required:
            enabled: false
        """;

    [Test]
    public async Task ShareUrl_V2Hash_RestoresYamlAndConfigInEditors()
    {
        var host = await PlaygroundUiTestHost.GetOrCreateAsync();
        var hash = PlaygroundSharePayload.Encode(
            new PlaygroundSharePayload.State(ShareYaml, ShareConfig, ".github/workflows/test.yml"));

        var values = await LoadEditorsFromShareHashAsync(host, hash);

        await Assert.That(NormalizeNewlines(values.Yaml)).IsEqualTo(NormalizeNewlines(ShareYaml));
        await Assert.That(NormalizeNewlines(values.Config)).IsEqualTo(NormalizeNewlines(ShareConfig));
        await Assert.That(values.FilePath).IsEqualTo(".github/workflows/test.yml");
    }

    private const string LockedYaml = """
        on: push
        jobs:
          ci:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
        """;

    private const string LockfileForLockedYaml = """
        version: 'v0.0.3'
        workflows:
            '.github/workflows/test.yml':
                - 'actions/checkout@v4'
        dependencies:
            'actions/checkout@v4':
                ref: 'v4'
                commit: 'sha1-11d5960a326750d5838078e36cf38b85af677262'
                owner_id: 44036562
                repo_id: 197814629
        """;

    [Test]
    public async Task ShareUrl_V2HashWithLockfile_RestoresLockfileTabAndLintUsesIt()
    {
        var host = await PlaygroundUiTestHost.GetOrCreateAsync();
        var hash = PlaygroundSharePayload.Encode(
            new PlaygroundSharePayload.State(LockedYaml, "", ".github/workflows/test.yml", LockfileForLockedYaml));
        var browser = await PlaygroundUiBrowserSession.GetBrowserAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        await PlaygroundUiLayoutTests.GotoPlaygroundAndWaitForLinterGridAsync(page, $"{host.BaseUrl.TrimEnd('/')}/?seitonTestHooks=1#{hash}");

        var restored = await page.EvaluateAsync<LockfileTabValues>(
            """
            () => ({
              lockfile: document.querySelector('#lockfile-editor .CodeMirror')?.CodeMirror?.getValue?.() ?? '',
              lockfileTabSelected: document.getElementById('lockfile-tab-btn')?.getAttribute('aria-selected') === 'true',
              lockfilePanelHidden: document.getElementById('lockfile-tabpanel')?.hidden ?? true,
            })
            """);
        await Assert.That(NormalizeNewlines(restored.Lockfile)).IsEqualTo(NormalizeNewlines(LockfileForLockedYaml));
        await Assert.That(restored.LockfileTabSelected).IsTrue();
        await Assert.That(restored.LockfilePanelHidden).IsFalse();

        // The share applies the lockfile once (version 1); the step it covers is not reported.
        var withLockfile = await RuleIdsAfterLintAsync(page, minConfigVersion: 1);
        await Assert.That(withLockfile).IsNotEmpty();
        await Assert.That(withLockfile).DoesNotContain("unpinned-uses");

        await page.EvaluateAsync("() => globalThis.__SEITON_PLAYGROUND_TEST__.setLockfile('')");
        var withoutLockfile = await RuleIdsAfterLintAsync(page, minConfigVersion: 2);
        await Assert.That(withoutLockfile).Contains("unpinned-uses");
    }

    [Test]
    public async Task ShareUrl_LegacyYamlOnlyHash_RestoresYamlOnly()
    {
        var host = await PlaygroundUiTestHost.GetOrCreateAsync();
        var hash = PlaygroundSharePayload.EncodeLegacyYamlOnly(ShareYaml);

        var values = await LoadEditorsFromShareHashAsync(host, hash);

        await Assert.That(NormalizeNewlines(values.Yaml)).IsEqualTo(NormalizeNewlines(ShareYaml));
        await Assert.That(values.Config).IsEqualTo("");
    }

    private static string NormalizeNewlines(string s)
        => s.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static async Task<EditorValues> LoadEditorsFromShareHashAsync(PlaygroundUiTestHost.HostState host, string hash)
    {
        var browser = await PlaygroundUiBrowserSession.GetBrowserAsync();
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        await PlaygroundUiLayoutTests.GotoPlaygroundAndWaitForLinterGridAsync(page, $"{host.BaseUrl}#{hash}");

        return await page.EvaluateAsync<EditorValues>(
            """
            () => {
              const yamlEl = document.querySelector('#editor .CodeMirror');
              const cfgEl = document.querySelector('#config-editor .CodeMirror');
              return {
                yaml: yamlEl?.CodeMirror?.getValue?.() ?? '',
                config: cfgEl?.CodeMirror?.getValue?.() ?? '',
                filePath: document.getElementById('filetype-select')?.value ?? '',
              };
            }
            """);
    }

    private static async Task<string[]> RuleIdsAfterLintAsync(Microsoft.Playwright.IPage page, int minConfigVersion)
    {
        await page.WaitForFunctionAsync(
            """
            (minVersion) => {
              const hooks = globalThis.__SEITON_PLAYGROUND_TEST__;
              return hooks?.getConfigVersion?.() >= minVersion && hooks.isCurrentEditorLinted();
            }
            """,
            minConfigVersion,
            new Microsoft.Playwright.PageWaitForFunctionOptions { Timeout = 30_000 });
        return await page.EvaluateAsync<string[]>(
            "() => [...document.querySelectorAll('#lint-result-body .rule-chip')].map((el) => el.textContent ?? '')");
    }

    private sealed class LockfileTabValues
    {
        public string Lockfile { get; set; } = "";
        public bool LockfileTabSelected { get; set; }
        public bool LockfilePanelHidden { get; set; }
    }

    private sealed class EditorValues
    {
        public string Yaml { get; set; } = "";
        public string Config { get; set; } = "";
        public string FilePath { get; set; } = "";
    }
}
