using UniversalPOS.Application.Sync;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 18: the one character PostgreSQL refuses is left out of an uploaded record; the rest stays as sent.</summary>
public class NullCharacterTests
{
    [Theory]
    [InlineData(@"{""n"":""a\u0000b""}", @"{""n"":""ab""}")]
    [InlineData(@"{""n"":""\u0000\u0000x""}", @"{""n"":""x""}")]
    [InlineData(@"{""n"":""a\\u0000b""}", @"{""n"":""a\\u0000b""}")]
    [InlineData(@"{""n"":""a\\\u0000b""}", @"{""n"":""a\\b""}")]
    [InlineData(@"{""n"":""\u00001""}", @"{""n"":""1""}")]
    [InlineData(@"{""n"":""plain \u0041""}", @"{""n"":""plain \u0041""}")]
    public void Only_the_null_character_goes(string sent, string kept) => ReceivePushBatchHandler.WithoutNulls(sent).ShouldBe(kept);
}
