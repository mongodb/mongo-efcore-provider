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
using Microsoft.Extensions.DependencyInjection;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.UnitTests.Infrastructure;

/// <summary>
/// The <c>AllowNonUtcDateTimes()</c> option is read by the singleton <see cref="BsonSerializerFactory"/>, so it is part of the
/// internal service provider's identity and the provider must reject a context that disagrees with a shared one.
/// </summary>
public static class MongoSingletonOptionsTests
{
    private class Ctx(DbContextOptions options) : DbContext(options);

    private static DbContextOptions Options(bool allow, IServiceProvider? internalServiceProvider = null)
    {
        var builder = new DbContextOptionsBuilder()
            .UseMongoDB("mongodb://localhost:27017", "UnitTests", o => o.AllowNonUtcDateTimes(allow))
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
        if (internalServiceProvider != null)
        {
            builder.UseInternalServiceProvider(internalServiceProvider);
        }

        return builder.Options;
    }

    private static BsonSerializerFactory Factory(DbContext context) => context.GetService<BsonSerializerFactory>();

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public static void Shared_internal_service_provider_rejects_a_context_with_a_different_AllowNonUtcDateTimes(bool first, bool second)
    {
        using var serviceProvider = new ServiceCollection().AddEntityFrameworkMongoDB().BuildServiceProvider();

        using var firstContext = new Ctx(Options(first, serviceProvider));
        Assert.Equal(first, Factory(firstContext).AllowNonUtcDateTimes);

        using var secondContext = new Ctx(Options(second, serviceProvider));
        var exception = Assert.Throws<InvalidOperationException>(() => Factory(secondContext));
        Assert.Contains("AllowNonUtcDateTimes", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void Shared_internal_service_provider_accepts_a_context_with_the_same_AllowNonUtcDateTimes(bool allow)
    {
        using var serviceProvider = new ServiceCollection().AddEntityFrameworkMongoDB().BuildServiceProvider();

        using var firstContext = new Ctx(Options(allow, serviceProvider));
        using var secondContext = new Ctx(Options(allow, serviceProvider));

        Assert.Same(Factory(firstContext), Factory(secondContext));
        Assert.Equal(allow, Factory(secondContext).AllowNonUtcDateTimes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void Serializer_factory_honours_the_option(bool allow)
    {
        using var context = new Ctx(Options(allow));

        var serializer = Factory(context).CreateTypeSerializer(typeof(DateTime));
        Assert.Equal(allow, Factory(context).AllowNonUtcDateTimes);
        Assert.Equal(allow, ReferenceEquals(serializer, MongoDB.Bson.Serialization.Serializers.DateTimeSerializer.Instance));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void AddMongoDB_gives_the_context_a_factory_that_honours_the_option(bool allow)
    {
        using var serviceProvider = new ServiceCollection()
            .AddMongoDB<Ctx>("mongodb://localhost:27017", "UnitTests", o => o.AllowNonUtcDateTimes(allow))
            .BuildServiceProvider();
        using var scope = serviceProvider.CreateScope();

        Assert.Equal(allow, Factory(scope.ServiceProvider.GetRequiredService<Ctx>()).AllowNonUtcDateTimes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void AddDbContextPool_gives_the_context_a_factory_that_honours_the_option(bool allow)
    {
        using var serviceProvider = new ServiceCollection()
            .AddDbContextPool<Ctx>(o => o.UseMongoDB("mongodb://localhost:27017", "UnitTests", m => m.AllowNonUtcDateTimes(allow)))
            .BuildServiceProvider();
        using var scope = serviceProvider.CreateScope();

        Assert.Equal(allow, Factory(scope.ServiceProvider.GetRequiredService<Ctx>()).AllowNonUtcDateTimes);
    }

    [Fact]
    public static void A_user_registered_factory_stays_strict_even_with_AllowNonUtcDateTimes()
    {
        var userFactory = new BsonSerializerFactory();
        using var serviceProvider = new ServiceCollection()
            .AddSingleton(userFactory)
            .AddEntityFrameworkMongoDB()
            .BuildServiceProvider();

        using var context = new Ctx(Options(allow: true, serviceProvider));

        Assert.Same(userFactory, Factory(context));
        Assert.False(Factory(context).AllowNonUtcDateTimes);
        Assert.IsType<UtcDateTimeSerializer>(Factory(context).CreateTypeSerializer(typeof(DateTime)));
    }
}
