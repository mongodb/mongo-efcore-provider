/* Copyright 2023-present MongoDB Inc.
*
* Licensed under the Apache License, Version 2.0 (the "License");
* you may not use this file except in compliance with the License.
* You may obtain a copy of the License at
*
* http://www.apache.org/licenses/LICENSE-2.0
*
* Unless required by applicable law or agreed to in writing, software
* distributed under the License is distributed on an "AS IS" BASIS,
* WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
* See the License for the specific language governing permissions and
* limitations under the License.
*/

using Microsoft.EntityFrameworkCore;
using MongoDB.Driver;

namespace MongoDB.EntityFrameworkCore.UnitTests.Infrastructure;

public static class MongoOptionsExtensionTest
{
    [Fact]
    public static void Can_set_connection_string_and_database_name()
    {
        var options = new MongoOptionsExtension()
            .WithConnectionString("mongodb://localhost:1234")
            .WithDatabaseName("MyDatabase");

        Assert.Equal("mongodb://localhost:1234", options.ConnectionString);
        Assert.Equal("MyDatabase", options.DatabaseName);
    }

    [Theory]
    [InlineData("SomeDatabase")]
    public static void Can_set_mongo_client_and_database_name(string databaseName)
    {
        var mongoClient = new MongoClient();

        var options = new MongoOptionsExtension()
            .WithMongoClient(mongoClient)
            .WithDatabaseName(databaseName);

        Assert.Same(mongoClient, options.MongoClient);
        Assert.Equal(databaseName, options.DatabaseName);
    }

    [Theory]
    [InlineData("SomeDatabase")]
    public static void Can_set_mongo_client_settings_and_database_name(string databaseName)
    {
        var mongoClientSettings = new MongoClientSettings();

        var dbOptions = new MongoOptionsExtension()
            .WithClientSettings(mongoClientSettings)
            .WithDatabaseName(databaseName);

        Assert.Same(mongoClientSettings, dbOptions.ClientSettings);
        Assert.Equal(databaseName, dbOptions.DatabaseName);
    }

    [Fact]
    public static void Throws_if_both_connection_string_and_mongo_client_set()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new MongoOptionsExtension()
            .WithMongoClient(new MongoClient())
            .WithConnectionString("mongodb://localhost:1234"));
        Assert.Contains(nameof(MongoClient), ex.Message);
        Assert.Contains(nameof(MongoOptionsExtension.ConnectionString), ex.Message);
    }

    [Fact]
    public static void Throws_if_both_connection_string_and_mongo_client_settings_set()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new MongoOptionsExtension()
            .WithClientSettings(new MongoClientSettings())
            .WithConnectionString("mongodb://localhost:1234"));
        Assert.Contains("ClientSettings", ex.Message);
        Assert.Contains(nameof(MongoOptionsExtension.ConnectionString), ex.Message);
    }

    [Fact]
    public static void Throws_if_both_mongo_client_and_mongo_client_settings_set()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new MongoOptionsExtension()
            .WithMongoClient(new MongoClient())
            .WithClientSettings(new MongoClientSettings()));
        Assert.Contains("ClientSettings", ex.Message);
        Assert.Contains(nameof(MongoClient), ex.Message);
    }

    [Fact]
    public static void Clone_preserves_crypt_extra_options_and_schema_mode_set_by_earlier_With_call()
    {
        var extraOptions = new Dictionary<string, object> {{"cryptSharedLibPath", "/some/path"}};

        var options = new MongoOptionsExtension()
            .WithCryptProvider(CryptProvider.AutoEncryptSharedLibrary, "/some/path", extraOptions)
            .WithQueryableEncryptionSchemaMode(QueryableEncryptionSchemaMode.Ignore)
            .WithDatabaseName("MyDatabase");

        Assert.Same(extraOptions, options.CryptExtraOptions);
        Assert.Equal(QueryableEncryptionSchemaMode.Ignore, options.QueryableEncryptionSchemaMode);
    }

    [Fact]
    public static void AllowNonUtcDateTimes_defaults_to_false_and_can_be_set()
    {
        Assert.False(new MongoOptionsExtension().AllowNonUtcDateTimes);
        Assert.True(new MongoOptionsExtension().WithAllowNonUtcDateTimes(true).AllowNonUtcDateTimes);
    }

    [Fact]
    public static void AllowNonUtcDateTimes_survives_cloning_through_other_With_methods()
    {
        var options = new MongoOptionsExtension()
            .WithAllowNonUtcDateTimes(true)
            .WithDatabaseName("MyDatabase");

        Assert.True(options.AllowNonUtcDateTimes);
    }

    [Fact]
    public static void AllowNonUtcDateTimes_makes_service_providers_differ()
    {
        var strict = new MongoOptionsExtension().WithConnectionString("mongodb://localhost:1234").WithDatabaseName("D");
        var lenient = strict.WithAllowNonUtcDateTimes(true);

        Assert.False(strict.Info.ShouldUseSameServiceProvider(lenient.Info));
        Assert.True(strict.Info.ShouldUseSameServiceProvider(strict.WithDatabaseName("D").Info));
        Assert.NotEqual(strict.Info.GetServiceProviderHashCode(), lenient.Info.GetServiceProviderHashCode());
    }

    [Fact]
    public static void AllowNonUtcDateTimes_can_be_set_through_the_options_builder()
    {
        var builder = new DbContextOptionsBuilder().UseMongoDB(
            "mongodb://localhost:1234", "MyDatabase", o => o.AllowNonUtcDateTimes());

        Assert.True(builder.Options.FindExtension<MongoOptionsExtension>()!.AllowNonUtcDateTimes);

        var unset = new DbContextOptionsBuilder().UseMongoDB("mongodb://localhost:1234", "MyDatabase");
        Assert.False(unset.Options.FindExtension<MongoOptionsExtension>()!.AllowNonUtcDateTimes);

        var off = new DbContextOptionsBuilder().UseMongoDB(
            "mongodb://localhost:1234", "MyDatabase", o => o.AllowNonUtcDateTimes().AllowNonUtcDateTimes(false));
        Assert.False(off.Options.FindExtension<MongoOptionsExtension>()!.AllowNonUtcDateTimes);
    }

    [Fact]
    public static void AllowNonUtcDateTimes_is_in_the_debug_info()
    {
        var strict = new Dictionary<string, string>();
        var lenient = new Dictionary<string, string>();

        new MongoOptionsExtension().Info.PopulateDebugInfo(strict);
        new MongoOptionsExtension().WithAllowNonUtcDateTimes(true).Info.PopulateDebugInfo(lenient);

        Assert.True(strict.ContainsKey("Mongo:AllowNonUtcDateTimes"));
        Assert.NotEqual(strict["Mongo:AllowNonUtcDateTimes"], lenient["Mongo:AllowNonUtcDateTimes"]);
    }
}
