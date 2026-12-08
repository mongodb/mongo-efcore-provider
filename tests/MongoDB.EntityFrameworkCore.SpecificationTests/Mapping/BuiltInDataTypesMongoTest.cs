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

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Driver;
using MongoDB.Driver.Core.Misc;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Mapping;

public class BuiltInDataTypesMongoTest(BuiltInDataTypesMongoTest.BuiltInDataTypesMongoFixture fixture)
    : BuiltInDataTypesTestBase<BuiltInDataTypesMongoTest.BuiltInDataTypesMongoFixture>(fixture)
{
    #if !EF8
    public override async Task Can_insert_and_read_back_with_string_key()
        => await base.Can_insert_and_read_back_with_string_key();

    public override Task Can_read_back_bool_mapped_as_int_through_navigation()
        => base.Can_read_back_bool_mapped_as_int_through_navigation();

    public override Task Can_read_back_mapped_enum_from_collection_first_or_default()
        => TestQueryProvider.IsDriverLinq
            // Fails: Cross-document navigation access issue EF-216
            ? AssertCrossDbSetGuard(() => base.Can_read_back_mapped_enum_from_collection_first_or_default())
            : base.Can_read_back_mapped_enum_from_collection_first_or_default();

    // Fails: Call ToString on DateTimeOffset EF-217
    [ConditionalFact (Skip = "Failing sometimes on latest server.")]
    public override async Task Object_to_string_conversion()
        => Assert.Contains(
            "Actual:   \"97\"",
            (await Assert.ThrowsAsync<EqualException>(() => base.Object_to_string_conversion())).Message);

    public override Task Optional_datetime_reading_null_from_database()
        => base.Optional_datetime_reading_null_from_database();
    #else
    public override void Can_insert_and_read_back_with_string_key()
        => base.Can_insert_and_read_back_with_string_key();

    public override void Can_read_back_bool_mapped_as_int_through_navigation()
        => base.Can_read_back_bool_mapped_as_int_through_navigation();

    public override void Can_read_back_mapped_enum_from_collection_first_or_default()
    {
        if (TestQueryProvider.IsDriverLinq)
        {
            // Fails: Cross-document navigation access issue EF-216
            AssertCrossDbSetGuard(
                Assert.Throws<InvalidOperationException>(() => base.Can_read_back_mapped_enum_from_collection_first_or_default()).Message);
        }
        else
        {
            base.Can_read_back_mapped_enum_from_collection_first_or_default();
        }
    }

    // Fails: Call ToString on DateTimeOffset EF-217
    [ConditionalFact (Skip = "Failing sometimes on latest server.")]
    public override void Object_to_string_conversion()
        => Assert.Contains(
            "Unsupported conversion from object to string in $convert with no onError value.",
            Assert.Throws<MongoCommandException>(() => base.Object_to_string_conversion()).Message);

    public override void Optional_datetime_reading_null_from_database()
        => base.Optional_datetime_reading_null_from_database();
    #endif

    private static async Task AssertCrossDbSetGuard(Func<Task> query)
        => AssertCrossDbSetGuard((await Assert.ThrowsAsync<InvalidOperationException>(query)).Message);

    // The guard must fire for the Animal -> AnimalIdentification navigation this test reads, not for an unrelated cross-DbSet query.
    private static void AssertCrossDbSetGuard(string message)
    {
        Assert.Contains("Unsupported cross-DbSet query", message);
        Assert.Contains("+Animal'", message);
        Assert.Contains("+AnimalIdentification'", message);
    }

    private static void AssertTranslationFailed(Action query)
        => Assert.Contains(
            CoreStrings.TranslationFailed("")[48..],
            Assert.Throws<InvalidOperationException>(query).Message);

    private static async Task AssertTranslationFailed(Func<Task> query)
        => Assert.Contains(
            CoreStrings.TranslationFailed("")[48..],
            (await Assert.ThrowsAsync<InvalidOperationException>(query)).Message);

    public class BuiltInDataTypesMongoFixture : BuiltInDataTypesFixtureBase
    {
        private ITestStoreFactory? _testStoreFactory;

        protected override string StoreName { get; } = TestDatabaseNamer.GetUniqueDatabaseName("BuiltInDataTypes");

        public TestServer TestServer { get; private set; }

        public override async LifetimeTask InitializeAsync()
        {
            TestServer = await TestServer.GetOrInitializeTestServerAsync(MongoCondition.None);
            _testStoreFactory = new MongoTestStoreFactory(TestServer);

            await base.InitializeAsync();
        }

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder.ConfigureWarnings(w => w.Ignore(MongoEventId.ColumnAttributeWithTypeUsed)));

        protected override ITestStoreFactory TestStoreFactory
            => _testStoreFactory!;

        public override bool StrictEquality
            => true;

        public override int IntegerPrecision
            => 53;

        public override bool SupportsAnsi
            => false;

        public override bool SupportsUnicodeToAnsiConversion
            => false;

        public override bool SupportsLargeStringComparisons
            => true;

        public override bool SupportsBinaryKeys
            => false;

        public override bool SupportsDecimalComparisons
            => true;

        public override DateTime DefaultDateTime
            => new();

        public override bool PreservesDateTimeKind
            => false;
    }
}
