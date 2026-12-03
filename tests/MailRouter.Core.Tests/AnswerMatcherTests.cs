using MailRouter.Core.Model;
using MailRouter.Core.Routing;

namespace MailRouter.Core.Tests;

public sealed class AnswerMatcherTests
{
    [Theory]
    [InlineData("A-C", "Albers", true)]
    [InlineData("A–C", "becker", true)]
    [InlineData("A - C", "Cramer", true)]
    [InlineData("A-C", "Dietrich", false)]
    [InlineData("A", "Ärger", true)]
    [InlineData("K", "K", true)]
    [InlineData("K", "  k ", true)]
    [InlineData("A-C", "", false)]
    [InlineData("A-C", "123", false)]
    public void LetterRange(string range, string answer, bool expected)
    {
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.LetterRange, Value = range };
        Assert.Equal(expected, AnswerMatcher.Matches(mapping, answer));
    }

    [Theory]
    [InlineData("Sch", "Schulz", true)]
    [InlineData("Sch", "Sommer", false)]
    [InlineData("Oe", "Özdemir", false)]
    [InlineData("St", "Strauß", true)]
    public void StartsWith(string value, string answer, bool expected)
    {
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.StartsWith, Value = value };
        Assert.Equal(expected, AnswerMatcher.Matches(mapping, answer));
    }

    [Fact]
    public void Equals_IgnoresCaseAndAccents()
    {
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.Equals, Value = "Beschwerde" };
        Assert.True(AnswerMatcher.Matches(mapping, " BESCHWERDE "));
        Assert.False(AnswerMatcher.Matches(mapping, "Beschwerden"));
    }

    [Fact]
    public void InvalidRange_Throws()
    {
        var mapping = new AnswerMapping { MatchKind = AnswerMatchKind.LetterRange, Value = "A-B-C" };
        Assert.Throws<FormatException>(() => AnswerMatcher.Matches(mapping, "Albers"));
    }

    [Theory]
    [InlineData("Müller", "MULLER")]
    [InlineData("Strauß", "STRAUSS")]
    [InlineData(" José ", "JOSE")]
    public void Normalizer(string input, string expected) => Assert.Equal(expected, AnswerNormalizer.Normalize(input));
}
