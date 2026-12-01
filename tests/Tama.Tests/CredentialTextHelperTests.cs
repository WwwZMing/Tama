using Tama.Core;
using Xunit;

namespace Tama.Tests;

public class CredentialTextHelperTests
{
    [Fact]
    public void BoundaryWhitespace_DetectsLeadingAndTrailingOnly()
    {
        Assert.False(CredentialTextHelper.HasBoundaryWhitespace(null));
        Assert.False(CredentialTextHelper.HasBoundaryWhitespace(""));
        Assert.False(CredentialTextHelper.HasBoundaryWhitespace("tomsmith"));
        Assert.False(CredentialTextHelper.HasBoundaryWhitespace("tom smith"));
        Assert.True(CredentialTextHelper.HasBoundaryWhitespace(" tomsmith"));
        Assert.True(CredentialTextHelper.HasBoundaryWhitespace("tomsmith "));
        Assert.True(CredentialTextHelper.HasBoundaryWhitespace("\ttomsmith"));
        Assert.True(CredentialTextHelper.HasBoundaryWhitespace("tomsmith\n"));
        Assert.Equal("tomsmith", CredentialTextHelper.TrimBoundaryWhitespace("  tomsmith\t "));
    }

    [Fact]
    public void FullWidthAndCjkPunctuation_DetectedAndConvertedToHalfWidth()
    {
        Assert.False(CredentialTextHelper.HasFullWidthChars("SuperSecretPassword!"));
        Assert.True(CredentialTextHelper.HasFullWidthChars("SuperSecretPassword！"));
        Assert.True(CredentialTextHelper.HasFullWidthChars("user＠example。com"));
        Assert.True(CredentialTextHelper.HasFullWidthChars("abc\u3000def"));
        Assert.True(CredentialTextHelper.HasFullWidthChars("pass【123】（测试）"));

        Assert.Equal("SuperSecretPassword!", CredentialTextHelper.ConvertFullWidthToHalfWidth("SuperSecretPassword！"));
        Assert.Equal("user@example.com", CredentialTextHelper.ConvertFullWidthToHalfWidth("user＠example。com"));
        Assert.Equal("abc def", CredentialTextHelper.ConvertFullWidthToHalfWidth("abc\u3000def"));
        Assert.Equal("pass[123](测试)", CredentialTextHelper.ConvertFullWidthToHalfWidth("pass【123】（测试）"));
        Assert.Equal("a,b,c;d:e?f!\"g\"'h'<i>$100",
            CredentialTextHelper.ConvertFullWidthToHalfWidth("a，b、c；d：e？f！“g”‘h’《i》￥100"));
    }

    [Fact]
    public void AnalyzeRuns_PreservesExactLengthAndSeparatesAnomalies()
    {
        Assert.Empty(CredentialTextHelper.AnalyzeRuns(""));

        var clean = CredentialTextHelper.AnalyzeRuns("SuperSecret!");
        Assert.Single(clean);
        Assert.Equal(CredentialRunKind.Normal, clean[0].Kind);
        Assert.Equal("SuperSecret!", clean[0].Text);

        var mixed = CredentialTextHelper.AnalyzeRuns("  tom！smith ");
        Assert.Equal(5, mixed.Count);
        Assert.Equal(new CredentialTextRun("··", CredentialRunKind.BoundaryWhitespace), mixed[0]);
        Assert.Equal(new CredentialTextRun("tom", CredentialRunKind.Normal), mixed[1]);
        Assert.Equal(new CredentialTextRun("！", CredentialRunKind.FullWidth), mixed[2]);
        Assert.Equal(new CredentialTextRun("smith", CredentialRunKind.Normal), mixed[3]);
        Assert.Equal(new CredentialTextRun("·", CredentialRunKind.BoundaryWhitespace), mixed[4]);

        var fullWidthSpace = CredentialTextHelper.AnalyzeRuns("\u3000abc");
        Assert.Equal(2, fullWidthSpace.Count);
        Assert.Equal(new CredentialTextRun("·", CredentialRunKind.FullWidth), fullWidthSpace[0]);
        Assert.Equal(new CredentialTextRun("abc", CredentialRunKind.Normal), fullWidthSpace[1]);
    }
}
