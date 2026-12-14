using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

namespace MongoDB.EntityFrameworkCore.FunctionalTests;

public class TestDatabaseNamerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Short")]
    [InlineData("AVeryLongStaticNameThatWouldPushTheDatabaseNamePastTheMongoDBLimitOfSixtyThreeCharacters")]
    public void Generated_names_are_within_the_MongoDB_length_limit(string? staticName)
    {
        var name = TestDatabaseNamer.GetUniqueDatabaseName(staticName);

        Assert.True(name.Length <= 63, $"'{name}' is {name.Length} characters.");
        Assert.StartsWith(TestDatabaseNamer.TestDatabasePrefix, name);
    }

    [Fact]
    public void Truncated_names_stay_unique()
    {
        var longName = new string('x', 100);

        var first = TestDatabaseNamer.GetUniqueDatabaseName(longName);
        var second = TestDatabaseNamer.GetUniqueDatabaseName(longName);

        Assert.NotEqual(first, second);
        Assert.Matches(@"-\d+$", first);
    }
}
