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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query.Factories;

namespace MongoDB.EntityFrameworkCore.UnitTests.Infrastructure;

/// <summary>
/// Tests that mutate process-wide query-provider state (<c>MongoOptionsExtension.DefaultQueryProvider</c>, environment
/// variables). UnitTests run in parallel, so these must not overlap with any other test.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideQueryProviderStateCollection
{
    public const string Name = "Process-wide query-provider state";
}

[Collection(ProcessWideQueryProviderStateCollection.Name)]
public class MongoOptionsExtensionDefaultQueryProviderTests
{
    [Fact]
    public void New_extension_uses_DefaultQueryProvider_and_explicit_mode_wins()
    {
        var saved = MongoOptionsExtension.DefaultQueryProvider;
        try
        {
            MongoOptionsExtension.DefaultQueryProvider = MongoQueryProvider.NativeOnly;
            var ext = new MongoOptionsExtension();
            Assert.Equal(MongoQueryProvider.NativeOnly, ext.QueryProvider);
            Assert.Equal(MongoQueryProvider.DriverLinq, ext.WithQueryProvider(MongoQueryProvider.DriverLinq).QueryProvider);
        }
        finally
        {
            MongoOptionsExtension.DefaultQueryProvider = saved;
        }
    }

    [Fact]
    public void Default_and_explicit_DriverLinq_extensions_share_a_service_provider_and_log_nothing_extra()
    {
        var saved = MongoOptionsExtension.DefaultQueryProvider;
        try
        {
            // The static default is what the test infrastructure of the other assemblies mutates; pin the literal first.
            MongoOptionsExtension.DefaultQueryProvider = MongoQueryProvider.DriverLinq;

            var byDefault = new MongoOptionsExtension().WithConnectionString("mongodb://localhost").WithDatabaseName("db");
            var explicitDriverLinq = byDefault.WithQueryProvider(MongoQueryProvider.DriverLinq);

            Assert.Equal(byDefault.Info.GetServiceProviderHashCode(), explicitDriverLinq.Info.GetServiceProviderHashCode());
            Assert.True(byDefault.Info.ShouldUseSameServiceProvider(explicitDriverLinq.Info));
            Assert.DoesNotContain("QueryProvider", byDefault.Info.LogFragment);
            Assert.Equal(byDefault.Info.LogFragment, explicitDriverLinq.Info.LogFragment);
        }
        finally
        {
            MongoOptionsExtension.DefaultQueryProvider = saved;
        }
    }

    [Fact]
    public void An_extension_captures_the_default_when_it_is_created()
    {
        var saved = MongoOptionsExtension.DefaultQueryProvider;
        try
        {
            MongoOptionsExtension.DefaultQueryProvider = MongoQueryProvider.DriverLinq;
            var created = new MongoOptionsExtension();

            MongoOptionsExtension.DefaultQueryProvider = MongoQueryProvider.NativeOnly;

            Assert.Equal(MongoQueryProvider.DriverLinq, created.QueryProvider);
            Assert.Equal(MongoQueryProvider.NativeOnly, new MongoOptionsExtension().QueryProvider);
        }
        finally
        {
            MongoOptionsExtension.DefaultQueryProvider = saved;
        }
    }

    // The UnitTests assembly never sets DefaultQueryProvider, so this pins the shipped default at every place it is
    // resolved, independent of MONGODB_EF_QUERY_PROVIDER.
    [Fact]
    public void Shipped_default_is_DriverLinq_at_every_resolution_point()
    {
        Assert.Equal(MongoQueryProvider.DriverLinq, new MongoOptionsExtension().QueryProvider);

        using var context = new DefaultContext(null);
        var dependencies = context.GetService<QueryCompilationContextDependencies>();
        var noMongoExtension = new DbContextOptionsBuilder().Options;

        // The registered factory reads the extension; the two-argument factory falls back when there is none; the
        // one-argument factory and the two-argument context are public constructors a subclass can bind to.
        Assert.Equal(
            MongoQueryProvider.DriverLinq,
            ((MongoQueryCompilationContext)context.GetService<IQueryCompilationContextFactory>().Create(async: false)).QueryProvider);
        Assert.Equal(
            MongoQueryProvider.DriverLinq,
            ((MongoQueryCompilationContext)new MongoQueryCompilationContextFactory(dependencies, noMongoExtension).Create(async: false)).QueryProvider);
        Assert.Equal(
            MongoQueryProvider.DriverLinq,
            ((MongoQueryCompilationContext)new MongoQueryCompilationContextFactory(dependencies).Create(async: false)).QueryProvider);
        Assert.Equal(MongoQueryProvider.DriverLinq, new MongoQueryCompilationContext(dependencies, async: false).QueryProvider);
    }

    [Fact]
    public void Explicit_Native_wins_over_the_default_when_resolved_through_the_factory()
    {
        using var context = new DefaultContext(MongoQueryProvider.Native);

        Assert.Equal(
            MongoQueryProvider.Native,
            ((MongoQueryCompilationContext)context.GetService<IQueryCompilationContextFactory>().Create(async: false)).QueryProvider);
    }

    private sealed class DefaultContext(MongoQueryProvider? queryProvider) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            // The process-wide service provider cache throws past twenty providers, which the rest of the suite can already reach.
            => optionsBuilder
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .UseMongoDB(
                "mongodb://localhost:27017", "db",
                o =>
                {
                    if (queryProvider is { } provider)
                    {
                        o.UseQueryProvider(provider);
                    }
                });
    }
}
