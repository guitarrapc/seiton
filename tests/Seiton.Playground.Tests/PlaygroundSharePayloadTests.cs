namespace Seiton.Playground.Tests;

[NotInParallel(PlaygroundTestParallelism.AssemblyLockKey)]
public sealed class PlaygroundSharePayloadTests
{
    private const string SampleYaml = "on: push\njobs:\n  test:\n    runs-on: ubuntu-latest\n";
    private const string SampleConfig = "rules:\n  runner-no-latest:\n    severity: warning\n";
    private const string SamplePath = ".github/workflows/ci.yml";

    [Test]
    public async Task EncodeDecode_V2RoundTrip_RestoresYamlConfigAndFilePath()
    {
        var state = new PlaygroundSharePayload.State(SampleYaml, SampleConfig, SamplePath);
        var hash = PlaygroundSharePayload.Encode(state);

        await Assert.That(PlaygroundSharePayload.TryDecode(hash, out var decoded, out var error)).IsTrue();
        await Assert.That(error).IsNull();
        await Assert.That(decoded!.Yaml).IsEqualTo(SampleYaml);
        await Assert.That(decoded.Config).IsEqualTo(SampleConfig);
        await Assert.That(decoded.FilePath).IsEqualTo(SamplePath);
    }

    [Test]
    public async Task EncodeDecode_V2WithEmptyConfig_RestoresEmptyConfig()
    {
        var state = new PlaygroundSharePayload.State(SampleYaml, "", SamplePath);
        var hash = PlaygroundSharePayload.Encode(state);

        await Assert.That(PlaygroundSharePayload.TryDecode(hash, out var decoded, out _)).IsTrue();
        await Assert.That(decoded!.Config).IsEqualTo("");
    }

    [Test]
    public async Task TryDecode_V1LegacyYamlOnly_RestoresYamlOnly()
    {
        var hash = PlaygroundSharePayload.EncodeLegacyYamlOnly(SampleYaml);

        await Assert.That(PlaygroundSharePayload.TryDecode(hash, out var decoded, out var error)).IsTrue();
        await Assert.That(error).IsNull();
        await Assert.That(decoded!.Yaml).IsEqualTo(SampleYaml);
        await Assert.That(decoded.Config).IsEqualTo("");
        await Assert.That(decoded.FilePath).IsEqualTo(PlaygroundSharePayload.DefaultFilePath);
    }

    [Test]
    public async Task TryDecode_InvalidBase64_ReturnsFalse()
    {
        await Assert.That(PlaygroundSharePayload.TryDecode("not!!!valid", out _, out var error)).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task TryDecode_CorruptZlibPayload_ReturnsFalse()
    {
        // Valid base64url wrapping bytes that are not a zlib deflate stream.
        var broken = PlaygroundSharePayload.EncodeLegacyYamlOnly("x");
        broken = broken[..^4] + "XXXX";

        await Assert.That(PlaygroundSharePayload.TryDecode(broken, out _, out var error)).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task Encode_YamlOnlyVariant_OmitsConfigFromPayload()
    {
        var full = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State(SampleYaml, SampleConfig, SamplePath));
        var yamlOnly = PlaygroundSharePayload.EncodeYamlOnly(SampleYaml, SamplePath);

        await Assert.That(yamlOnly.Length < full.Length).IsTrue();
        await Assert.That(PlaygroundSharePayload.TryDecode(yamlOnly, out var decoded, out _)).IsTrue();
        await Assert.That(decoded!.Yaml).IsEqualTo(SampleYaml);
        await Assert.That(decoded.Config).IsEqualTo("");
    }

    [Test]
    public async Task FormatClipboardBundle_ContainsWorkflowAndConfigSections()
    {
        var text = PlaygroundSharePayload.FormatClipboardBundle(SampleYaml, SampleConfig, SamplePath);

        await Assert.That(text).Contains(SampleYaml);
        await Assert.That(text).Contains(SampleConfig);
        await Assert.That(text).Contains(SamplePath);
        await Assert.That(text).Contains("workflow", StringComparison.OrdinalIgnoreCase);
        await Assert.That(text).Contains("config", StringComparison.OrdinalIgnoreCase);
    }

    [Test]
    public async Task Encode_V2_UsesBase64UrlAlphabet()
    {
        var hash = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State(SampleYaml, SampleConfig, SamplePath));
        await Assert.That(hash.Contains('+')).IsFalse();
        await Assert.That(hash.Contains('/')).IsFalse();
        await Assert.That(hash.Contains('=')).IsFalse();
    }

    [Test]
    public async Task IsWithinShareLimits_ShortHash_ReturnsTrue()
    {
        var hash = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State("on: push\n", "", SamplePath));
        await Assert.That(PlaygroundSharePayload.IsHashWithinLimits(hash)).IsTrue();
    }

    [Test]
    public async Task IsWithinShareLimits_HashOverLimit_ReturnsFalse()
    {
        var over = new string('a', PlaygroundSharePayload.MaxHashLength + 1);
        await Assert.That(PlaygroundSharePayload.IsHashWithinLimits(over)).IsFalse();
    }

    [Test]
    public async Task IsWithinShareLimits_UrlOverLimit_ReturnsFalse()
    {
        var over = $"https://example.invalid/#{new string('a', PlaygroundSharePayload.MaxUrlLength)}";
        await Assert.That(PlaygroundSharePayload.IsUrlWithinLimits(over)).IsFalse();
    }

    [Test]
    public async Task TryDecode_V2BlankPath_FallsBackToDefaultPath()
    {
        var hash = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State(SampleYaml, SampleConfig, "  "));
        await Assert.That(PlaygroundSharePayload.TryDecode(hash, out var decoded, out _)).IsTrue();
        await Assert.That(decoded!.FilePath).IsEqualTo(PlaygroundSharePayload.DefaultFilePath);
    }

    [Test]
    public async Task EncodeDecode_V2WithLockfile_RestoresLockfile()
    {
        var hash = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State(SampleYaml, SampleConfig, SamplePath, SampleLockfile));

        await Assert.That(PlaygroundSharePayload.TryDecode(hash, out var decoded, out _)).IsTrue();
        await Assert.That(decoded!.Lockfile).IsEqualTo(SampleLockfile);
        await Assert.That(decoded.Config).IsEqualTo(SampleConfig);
        await Assert.That(PayloadJson(hash)).Contains("\"l\":");
    }

    [Test]
    public async Task Encode_EmptyLockfile_OmitsLockfileKey()
    {
        var hash = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State(SampleYaml, SampleConfig, SamplePath, ""));

        await Assert.That(PayloadJson(hash)).DoesNotContain("\"l\":");
        await Assert.That(PlaygroundSharePayload.TryDecode(hash, out var decoded, out _)).IsTrue();
        await Assert.That(decoded!.Lockfile).IsEqualTo("");
    }

    [Test]
    public async Task TryDecode_PayloadWithoutLockfile_RestoresEmptyLockfile()
    {
        var v2 = PlaygroundSharePayload.Encode(new PlaygroundSharePayload.State(SampleYaml, SampleConfig, SamplePath));
        var v1 = PlaygroundSharePayload.EncodeLegacyYamlOnly(SampleYaml);

        await Assert.That(PlaygroundSharePayload.TryDecode(v2, out var fromV2, out _)).IsTrue();
        await Assert.That(PlaygroundSharePayload.TryDecode(v1, out var fromV1, out _)).IsTrue();
        await Assert.That(fromV2!.Lockfile).IsEqualTo("");
        await Assert.That(fromV1!.Lockfile).IsEqualTo("");
    }

    [Test]
    public async Task Encode_YamlOnlyVariant_OmitsLockfileFromPayload()
    {
        var yamlOnly = PlaygroundSharePayload.EncodeYamlOnly(SampleYaml, SamplePath);

        await Assert.That(PlaygroundSharePayload.TryDecode(yamlOnly, out var decoded, out _)).IsTrue();
        await Assert.That(decoded!.Lockfile).IsEqualTo("");
    }

    [Test]
    public async Task FormatClipboardBundle_WithLockfile_ContainsLockfileSection()
    {
        var withLockfile = PlaygroundSharePayload.FormatClipboardBundle(SampleYaml, SampleConfig, SamplePath, SampleLockfile);
        var withoutLockfile = PlaygroundSharePayload.FormatClipboardBundle(SampleYaml, SampleConfig, SamplePath);

        await Assert.That(withLockfile).Contains("--- lockfile ---\n" + SampleLockfile);
        await Assert.That(withLockfile.IndexOf("--- config ---", StringComparison.Ordinal)).IsLessThan(withLockfile.IndexOf("--- lockfile ---", StringComparison.Ordinal));
        await Assert.That(withoutLockfile).DoesNotContain("--- lockfile ---");
    }

    private const string SampleLockfile = "version: 'v0.0.3'\nworkflows:\n  '.github/workflows/ci.yml': []\n";

    private static string PayloadJson(string hash)
    {
        var base64 = hash.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        using var input = new MemoryStream(Convert.FromBase64String(base64));
        using var inflate = new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(inflate);
        return reader.ReadToEnd();
    }
}
