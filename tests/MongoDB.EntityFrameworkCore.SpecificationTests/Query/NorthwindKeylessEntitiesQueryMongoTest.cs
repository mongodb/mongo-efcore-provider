using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
#if !EF11
using Xunit.Abstractions;
#endif
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindKeylessEntitiesQueryMongoTest : NorthwindKeylessEntitiesQueryTestBase<
    NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindKeylessEntitiesQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        ClearLog();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task KeylessEntity_simple(bool async)
    {
        await base.KeylessEntity_simple(async);

        AssertMql(
            """
Customers.
""");
    }

    public override async Task KeylessEntity_where_simple(bool async)
    {
        await base.KeylessEntity_where_simple(async);

        AssertMql(
            """
Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
""");
    }

    public override async Task KeylessEntity_by_database_view(bool async)
    {
#if EF11
        // Fails: Views are not supported EF-X007. On EF11 the query now fails materializing the mapped collection
        // instead of returning wrong data.
        Assert.Contains(
            "Document element is missing for required non-nullable property 'CategoryName'",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.KeylessEntity_by_database_view(async))).Message);
#else
        // Fails: Views are not supported, so this returns all entities from mapped collection (driver-LINQ
        // mode, which executes and returns wrong data). EF-X007. Native-only mode also rejects the query as
        // a translation failure, but only after logging the same bare collection scan.
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.KeylessEntity_by_database_view(async), typeof(EqualException));
#endif

        AssertMql(
            """
            Products.
            """);
    }

    public override async Task Entity_mapped_to_view_on_right_side_of_join(bool async)
    {
        await base.Entity_mapped_to_view_on_right_side_of_join(async);

        AssertMql(
            """
Orders.{ "$lookup" : { "from" : "Products", "localField" : "CustomerID", "foreignField" : "CategoryName", "as" : "_lookup_ProductView" } }, { "$unwind" : { "path" : "$_lookup_ProductView", "preserveNullAndEmptyArrays" : true } }, { "$project" : { "Order" : "$$ROOT", "_lookup_ProductView" : "$_lookup_ProductView", "_id" : 0 } }
""");
    }

    public override async Task KeylessEntity_with_nav_defining_query(bool async)
    {
        // Fails: Defining queries are not supported (driver-LINQ mode, which executes and returns wrong
        // data). EF-X007. Native-only mode also rejects the query as a translation failure, but only after
        // logging the same pipeline.
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.KeylessEntity_with_nav_defining_query(async), typeof(EqualException));

        AssertMql(
            """
CustomerQueryWithQueryFilter.{ "$match" : { "OrderCount" : { "$gt" : 0 } } }
""");
    }

    public override async Task KeylessEntity_with_mixed_tracking(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.KeylessEntity_with_mixed_tracking(async));

        AssertMql();
    }

    public override async Task KeylessEntity_with_included_nav(bool async)
    {
        // Fails: Include on keyless entity not supported (no primary key for $lookup join) EF-X019
        await AssertTranslationFailed(() => base.KeylessEntity_with_included_nav(async));

        AssertMql();
    }

    public override async Task KeylessEntity_with_defining_query(bool async)
    {
        await base.KeylessEntity_with_defining_query(async);

        AssertMql(
            """
Orders.{ "$match" : { "CustomerID" : { "$eq" : "ALFKI" } } }
""");
    }

    public override async Task KeylessEntity_with_defining_query_and_correlated_collection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.KeylessEntity_with_defining_query_and_correlated_collection(async));

        AssertMql();
    }

    public override async Task KeylessEntity_select_where_navigation(bool async)
    {
        await base.KeylessEntity_select_where_navigation(async);

        AssertMql(
            """
Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$match" : { "_lookup_Customer.City" : { "$eq" : "Seattle" } } }
""");
    }

    public override async Task KeylessEntity_select_where_navigation_multi_level(bool async)
    {
#if EF8 || EF9
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.KeylessEntity_select_where_navigation_multi_level(async));

        AssertMql();
#else
        await AssertNoMultiCollectionQuerySupport(() => base.KeylessEntity_select_where_navigation_multi_level(async));

        AssertMql(
        );
#endif
    }

    public override async Task KeylessEntity_with_included_navs_multi_level(bool async)
    {
        // Fails: Include on keyless entity not supported (no primary key for $lookup join) EF-X019
        await AssertTranslationFailed(() => base.KeylessEntity_with_included_navs_multi_level(async));

        AssertMql();
    }

    public override async Task KeylessEntity_groupby(bool async)
    {
        await base.KeylessEntity_groupby(async);

        AssertMql(
            """
Customers.{ "$group" : { "_id" : "$City", "Count" : { "$sum" : 1 }, "Sum" : { "$sum" : { "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Address", null] }, null] }, "then" : null, "else" : { "$strLenCP" : "$Address" } } } } } }, { "$project" : { "Key" : "$_id", "Count" : "$Count", "Sum" : "$Sum", "_id" : 0 } }
""");
    }

    public override async Task Collection_correlated_with_keyless_entity_in_predicate_works(bool async)
    {
        await base.Collection_correlated_with_keyless_entity_in_predicate_works(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Customers", "localField" : "City", "foreignField" : "City", "as" : "_lookup_Customer_City_City" } }, { "$match" : { "_lookup_Customer_City_City.0" : { "$exists" : true } } }, { "$sort" : { "ContactName" : 1 } }, { "$limit" : 2 }, { "$project" : { "City" : "$City", "ContactName" : "$ContactName", "_id" : 0 } }
""");
    }

    public override async Task Auto_initialized_view_set(bool async)
    {
        await base.Auto_initialized_view_set(async);

        AssertMql(
            """
Customers.
""");
    }

    public override async Task Count_over_keyless_entity(bool async)
    {
        await base.Count_over_keyless_entity(async);

        AssertMql(
            """
Customers.{ "$count" : "v" }
""");
    }

    public override async Task Count_over_keyless_entity_with_pushdown(bool async)
    {
        await base.Count_over_keyless_entity_with_pushdown(async);

        AssertMql(
            """
Customers.{ "$sort" : { "ContactTitle" : 1 } }, { "$limit" : 10 }, { "$count" : "v" }
""");
    }

    public override async Task Count_over_keyless_entity_with_pushdown_empty_projection(bool async)
    {
        await base.Count_over_keyless_entity_with_pushdown_empty_projection(async);

        AssertMql(
            """
Customers.{ "$limit" : 10 }, { "$count" : "v" }
""");
    }

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected override void ClearLog()
        => Fixture.TestMqlLoggerFactory.Clear();

    // Fails: Cross-document navigation access issue EF-216
    private static Task AssertNoMultiCollectionQuerySupport(Func<Task> query)
        => MongoSpecTestHelpers.AssertNoMultiCollectionQuerySupportAsync(query);

    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
}
