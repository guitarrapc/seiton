using System.Text;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed class ExprTypeTests
{
    private static readonly ObjectExprType Strict = ExprType.Object(
        new Dictionary<Utf8String, ExprType>
        {
            { new Utf8String("Name"u8), ExprType.String },
            { new Utf8String("name"u8), ExprType.Number },
            { new Utf8String("last"u8), ExprType.Bool },
        },
        strict: true);

    private static readonly ObjectExprType WithDynamic = ExprType.Object(
        new Dictionary<Utf8String, ExprType> { { new Utf8String("name"u8), ExprType.Number } },
        dynamicPropertyType: ExprType.String);

    private static readonly ObjectExprType Untyped = ExprType.Object();

    [Test]
    [Arguments("Name", "string")]
    [Arguments("name", "string")]
    [Arguments("NAME", "string")]
    [Arguments("LAST", "bool")]
    [Arguments("las", null)]
    [Arguments("", null)]
    public async Task TryGetProperty_StrictObject_ReturnsFirstNameThatMatchesWithoutCase(string name, string? expected)
    {
        var found = Strict.TryGetProperty(Encoding.UTF8.GetBytes(name), out var type);

        await Assert.That(found).IsEqualTo(expected is not null);
        await Assert.That(type.TypeName).IsEqualTo(expected ?? "any");
    }

    [Test]
    public async Task TryGetProperty_UnknownName_UsesDynamicPropertyType()
    {
        var found = WithDynamic.TryGetProperty("other"u8, out var type);

        await Assert.That(found).IsTrue();
        await Assert.That(type.TypeName).IsEqualTo("string");
    }

    [Test]
    public async Task TryGetProperty_DoesNotAllocate()
    {
        // The first lookup may allocate, because it can load types.
        LookUp();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            LookUp();
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);

        static void LookUp()
        {
            Strict.TryGetProperty("name"u8, out _);
            Strict.TryGetProperty("LAST"u8, out _);
            Strict.TryGetProperty("missing"u8, out _);
            WithDynamic.TryGetProperty("missing"u8, out _);
            Untyped.TryGetProperty("missing"u8, out _);
        }
    }
}
