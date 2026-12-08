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

#if EF11
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Update;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Serializers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Storage;

/// <summary>
/// From EF11 a unique index can have a member of a complex type. That member is a property of the complex type, with
/// original values and a key comparer, so <see cref="MongoUniqueValueOrderer"/> orders by it like any other. The provider
/// does not support complex types yet (<c>MongoModelValidator</c> rejects them), so the model here is not validated and
/// these tests are the only coverage of the branch.
/// </summary>
public class MongoUniqueValueOrdererComplexIndexTests : IDisposable
{
    private class Place
    {
        public Guid Id { get; set; }
        public string? Name { get; set; }
        public Address Address { get; set; } = new();
    }

    private class Address
    {
        public string? Code { get; set; }
    }

    private class NoValidation : IModelValidator
    {
        public void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
        {
        }
    }

    private class PlaceContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Place> Places { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Place>().HasIndex(p => p.Name).IsUnique();
            modelBuilder.Entity<Place>().ComplexProperty(p => p.Address);
            modelBuilder.Entity<Place>().HasIndex(p => p.Address.Code).IsUnique();
        }
    }

    private readonly PlaceContext _db = new(
        new DbContextOptionsBuilder<PlaceContext>()
            .UseMongoDB("mongodb://localhost:27017", "UnitTests")
            .ReplaceService<IModelValidator, NoValidation>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options);

    public void Dispose() => _db.Dispose();

    private IUpdateEntry EntryFor(object entity)
        => (IUpdateEntry)_db.Entry(entity).GetInfrastructure();

    private MongoUpdate Change(string from, string to, string code)
    {
        var place = new Place { Id = Guid.NewGuid(), Name = from, Address = { Code = Guid.NewGuid().ToString() } };
        _db.Attach(place);
        place.Name = to;
        place.Address.Code = code;
        _db.ChangeTracker.DetectChanges();
        return Assert.Single(MongoUpdate.CreateAll([EntryFor(place)], new BsonSerializerFactory()));
    }

    private MongoUpdate ChangeCode(string from, string to)
    {
        var place = new Place { Id = Guid.NewGuid(), Name = Guid.NewGuid().ToString(), Address = { Code = from } };
        _db.Attach(place);
        place.Address.Code = to;
        _db.ChangeTracker.DetectChanges();
        return Assert.Single(MongoUpdate.CreateAll([EntryFor(place)], new BsonSerializerFactory()));
    }

    [Fact]
    public void A_unique_index_over_a_member_of_a_complex_type_orders_updates_like_any_other()
    {
        // The member is a property of the complex type: it has original values and a key comparer, so it is not skipped.
        var index = _db.Model.FindEntityType(typeof(Place))!.GetIndexes().Single(i => i.Properties[0].Name == "Code");
        Assert.IsAssignableFrom<IProperty>(index.Properties[0]);
        Assert.IsAssignableFrom<IComplexType>(((IProperty)index.Properties[0]).DeclaringType);

        var takes = ChangeCode("x", "a");
        var frees = ChangeCode("a", "b");

        Assert.Equal([frees, takes], MongoUniqueValueOrderer.Order([takes, frees]));
        Assert.Equal([frees, takes], MongoUniqueValueOrderer.Order([frees, takes]));
    }

    [Fact]
    public void An_unrelated_unique_index_still_orders_when_the_complex_member_index_has_no_conflict()
    {
        var takes = Change("x", "a", "1");
        var frees = Change("a", "b", "2");

        Assert.Equal([frees, takes], MongoUniqueValueOrderer.Order([takes, frees]));
    }

    [Fact]
    public void A_replace_in_a_collection_with_an_index_over_a_complex_type_member_orders_by_both()
    {
        var takes = Change("x", "a", "1");

        var stored = new Place { Id = Guid.NewGuid(), Name = "a", Address = { Code = "3" } };
        _db.Attach(stored);
        _db.Remove(stored);
        var replacement = new Place { Id = stored.Id, Name = "b", Address = { Code = "4" } };
        _db.Add(replacement);
        var frees = Assert.Single(MongoUpdate.CreateAll([EntryFor(replacement)], new BsonSerializerFactory()));

        Assert.Equal([frees, takes], MongoUniqueValueOrderer.Order([takes, frees]));
    }
}
#endif
