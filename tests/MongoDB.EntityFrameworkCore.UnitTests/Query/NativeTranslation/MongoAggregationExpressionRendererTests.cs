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

using System;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

/// <summary>
/// Unit tests for <see cref="MongoAggregationExpressionRenderer"/>.
/// </summary>
public class MongoAggregationExpressionRendererTests
{
    private class Customer
    {
        public MongoDB.Bson.ObjectId Id { get; set; }
        public int Age { get; set; }
        public int Score { get; set; }
        public string Status { get; set; } = "";
        public string Nickname { get; set; } = "";
        public bool IsActive { get; set; }
    }

    private static IProperty GetProperty<T>(string propertyName) where T : class
    {
        using var db = SingleEntityDbContext.Create<T>();
        return db.Model.FindEntityType(typeof(T))!.FindProperty(propertyName)!;
    }

    // Field-to-field comparison → { $eq: ['$Age', '$Score'] }

    [Fact]
    public void Renders_field_to_field_comparison()
    {
        var age = GetProperty<Customer>("Age");
        var score = GetProperty<Customer>("Score");
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoFieldExpression(age, "Age"),
            new MongoFieldExpression(score, "Score"));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(BsonValue.Create(BsonDocument.Parse("{ $eq: ['$Age', '$Score'] }")), rendered);
    }

    // Arithmetic operand → { $gt: [ { $add: ['$Age', '$Score'] }, 5 ] }

    [Fact]
    public void Renders_arithmetic_operand()
    {
        var age = GetProperty<Customer>("Age");
        var score = GetProperty<Customer>("Score");
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoBinaryExpression(MongoBinaryOperator.Add,
                new MongoFieldExpression(age, "Age"),
                new MongoFieldExpression(score, "Score")),
            new MongoConstantExpression(5, age));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(BsonValue.Create(BsonDocument.Parse("{ $gt: [ { $add: ['$Age', '$Score'] }, 5 ] }")), rendered);
    }

    // MongoFilteredSizeExpression rendering

    [Fact]
    public void Filtered_size_renders_as_size_over_filter_with_ifNull()
    {
        var placeholders = new PlaceholderTable();
        var node = new MongoFilteredSizeExpression(
            "Posts",
            new MongoBinaryExpression(
                MongoBinaryOperator.GreaterThan,
                new MongoElementRefExpression("Rank", typeof(int)),
                new MongoConstantExpression(0, forSerialization: null)),
            typeof(int));

        var rendered = MongoAggregationExpressionRenderer.Render(node, placeholders);

        Assert.Equal(
            BsonDocument.Parse(
                """
                { "$size": { "$filter": {
                    "input": { "$ifNull": ["$Posts", []] },
                    "as": "e",
                    "cond": { "$gt": ["$$e.Rank", 0] } } } }
                """),
            rendered);
    }

    [Fact]
    public void Nested_filtered_size_gives_each_level_its_own_variable()
    {
        var placeholders = new PlaceholderTable();
        var inner = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoFilteredSizeExpression(
                "Comments",
                new MongoBinaryExpression(
                    MongoBinaryOperator.GreaterThan,
                    new MongoElementRefExpression("Age", typeof(int)),
                    new MongoConstantExpression(0, forSerialization: null)),
                typeof(int)),
            new MongoConstantExpression(1, forSerialization: null));

        var rendered = MongoAggregationExpressionRenderer.Render(
            new MongoFilteredSizeExpression("Posts", inner, typeof(int)), placeholders);

        // The inner array path is relative to the outer variable, and the inner predicate to the inner
        // variable. Getting either wrong reads the wrong array.
        var json = rendered.ToJson();
        Assert.Contains("\"$$e.Comments\"", json);
        Assert.Contains("\"$$ee.Age\"", json);
    }

    [Fact]
    public void Existing_nodes_render_unchanged_when_no_element_variable_is_in_scope()
    {
        var placeholders = new PlaceholderTable();
        var rendered = MongoAggregationExpressionRenderer.Render(
            new MongoSizeExpression("Posts", typeof(int), nullSafe: true), placeholders);

        Assert.Equal(
            BsonDocument.Parse("""{ "$size": { "$ifNull": ["$Posts", []] } }"""),
            rendered);
    }

    // Integer division

    [Fact]
    public void IntegerDivide_renders_as_trunc_over_divide()
    {
        var age = GetProperty<Customer>("Age");
        var score = GetProperty<Customer>("Score");

        var rendered = MongoAggregationExpressionRenderer.Render(
            new MongoBinaryExpression(
                MongoBinaryOperator.IntegerDivide,
                new MongoFieldExpression(age, "Age"),
                new MongoFieldExpression(score, "Score")),
            new PlaceholderTable());

        Assert.Equal(
            BsonDocument.Parse("""{ "$trunc": { "$divide": ["$Age", "$Score"] } }"""),
            rendered);
    }

    [Fact]
    public void Plain_Divide_still_renders_unwrapped()
    {
        // Non-integral division must not be truncated; separate from the row above so merging the two arms fails.
        var age = GetProperty<Customer>("Age");
        var score = GetProperty<Customer>("Score");

        var rendered = MongoAggregationExpressionRenderer.Render(
            new MongoBinaryExpression(
                MongoBinaryOperator.Divide,
                new MongoFieldExpression(age, "Age"),
                new MongoFieldExpression(score, "Score")),
            new PlaceholderTable());

        Assert.Equal(
            BsonDocument.Parse("""{ "$divide": ["$Age", "$Score"] }"""),
            rendered);
    }

    // MongoInExpression / MongoUnaryExpression aggregation-dialect arms

    [Fact]
    public void CanRender_reports_true_for_MongoInExpression()
    {
        var status = GetProperty<Customer>("Status");
        var field = new MongoFieldExpression(status, "Status");
        var values = new MongoConstantExpression(new[] { "A", "B" }, status);
        var node = new MongoInExpression(field, values, negated: false);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));

        var placeholders = new PlaceholderTable();
        var rendered = MongoAggregationExpressionRenderer.Render(node, placeholders);
        Assert.Equal(new BsonDocument("$in", new BsonArray { "$Status", new BsonDocument("$literal", new BsonArray { "A", "B" }) }), rendered);
    }

    [Fact]
    public void CanRender_reports_true_for_negated_MongoInExpression()
    {
        var status = GetProperty<Customer>("Status");
        var field = new MongoFieldExpression(status, "Status");
        var values = new MongoConstantExpression(new[] { "A" }, status);
        var node = new MongoInExpression(field, values, negated: true);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));

        var placeholders = new PlaceholderTable();
        var rendered = MongoAggregationExpressionRenderer.Render(node, placeholders);
        Assert.Equal(
            new BsonDocument("$not", new BsonArray { new BsonDocument("$in", new BsonArray { "$Status", new BsonDocument("$literal", new BsonArray { "A" }) }) }),
            rendered);
    }

    [Fact]
    public void CanRender_reports_true_for_MongoUnaryExpression_Not_over_a_renderable_operand()
    {
        var isActive = GetProperty<Customer>("IsActive");
        var field = new MongoFieldExpression(isActive, "IsActive");
        var node = new MongoUnaryExpression(MongoUnaryOperator.Not, field);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));

        var placeholders = new PlaceholderTable();
        var rendered = MongoAggregationExpressionRenderer.Render(node, placeholders);
        Assert.Equal(new BsonDocument("$not", new BsonArray { "$IsActive" }), rendered);
    }

    [Fact]
    public void CanRender_reports_true_for_MongoInExpression_over_value_list_of_parameters()
    {
        // `new[] { prm1, prm2 }.Contains(c.Age)` with separately-parameterized locals — the
        // MongoValueListExpression shape TranslateInValues produces.
        var status = GetProperty<Customer>("Status");
        var field = new MongoFieldExpression(status, "Status");
        var values = new MongoValueListExpression(
        [
            new MongoParameterExpression("p0", status),
            new MongoParameterExpression("p1", status)
        ]);
        var node = new MongoInExpression(field, values, negated: false);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));

        var placeholders = new PlaceholderTable();
        var rendered = Assert.IsType<BsonDocument>(MongoAggregationExpressionRenderer.Render(node, placeholders));
        var operands = Assert.IsType<BsonArray>(rendered["$in"]);
        Assert.Equal("$Status", operands[0]);
        var inArray = Assert.IsType<BsonArray>(Assert.IsType<BsonDocument>(operands[1])["$literal"]);
        Assert.Equal(2, inArray.Count);
        Assert.True(PlaceholderTable.TryGetPlaceholderIndex(inArray[0], out var index0));
        Assert.Equal(0, index0);
        Assert.True(PlaceholderTable.TryGetPlaceholderIndex(inArray[1], out var index1));
        Assert.Equal(1, index1);
    }

    [Fact]
    public void CanRender_reports_false_for_MongoInExpression_over_unrenderable_values()
    {
        // Neither constant enumerable nor parameter: MongoValueRenderer.IsRenderableInValues must decline what RenderInValues throws on.
        var status = GetProperty<Customer>("Status");
        var field = new MongoFieldExpression(status, "Status");
        var node = new MongoInExpression(field, new MongoFieldExpression(status, "Other"), negated: false);

        Assert.False(MongoAggregationExpressionRenderer.CanRender(node));
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable()));
    }

    // CanRender

    // MemberData rows are boxed as object: a public [Theory] can't expose internal MongoExpression (CS0051).
    // Same idiom as MongoExpressionNegatorTests.

    [Theory]
    [MemberData(nameof(RenderableNodes))]
    public void CanRender_admits_exactly_what_Render_renders(object node)
    {
        var expr = (MongoExpression)node;
        Assert.True(MongoAggregationExpressionRenderer.CanRender(expr));
        // Prove Render really handles it, so CanRender and Render can't drift.
        _ = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());
    }

    [Theory]
    [MemberData(nameof(UnrenderableNodes))]
    public void CanRender_declines_what_Render_would_throw_on(object node)
    {
        var expr = (MongoExpression)node;
        Assert.False(MongoAggregationExpressionRenderer.CanRender(expr));
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable()));
    }

    public static IEnumerable<object[]> RenderableNodes()
    {
        var age = GetProperty<Customer>("Age");
        var score = GetProperty<Customer>("Score");

        // A field ref, an element ref, a constant, a parameter.
        yield return [new MongoFieldExpression(age, "Age")];
        yield return [new MongoElementRefExpression("Age", typeof(int))];
        yield return [new MongoConstantExpression(5, age)];
        yield return [new MongoParameterExpression("__p_0", age)];

        // Each comparison operator.
        foreach (var op in new[]
                 {
                     MongoBinaryOperator.Equal,
                     MongoBinaryOperator.NotEqual,
                     MongoBinaryOperator.LessThan,
                     MongoBinaryOperator.LessThanOrEqual,
                     MongoBinaryOperator.GreaterThan,
                     MongoBinaryOperator.GreaterThanOrEqual
                 })
        {
            yield return
            [
                new MongoBinaryExpression(op, new MongoFieldExpression(age, "Age"), new MongoConstantExpression(5, age))
            ];
        }

        // AndAlso, OrElse.
        yield return
        [
            new MongoBinaryExpression(
                MongoBinaryOperator.AndAlso,
                new MongoBinaryExpression(MongoBinaryOperator.GreaterThan, new MongoFieldExpression(age, "Age"),
                    new MongoConstantExpression(5, age)),
                new MongoBinaryExpression(MongoBinaryOperator.LessThan, new MongoFieldExpression(score, "Score"),
                    new MongoConstantExpression(100, score)))
        ];
        yield return
        [
            new MongoBinaryExpression(
                MongoBinaryOperator.OrElse,
                new MongoBinaryExpression(MongoBinaryOperator.GreaterThan, new MongoFieldExpression(age, "Age"),
                    new MongoConstantExpression(5, age)),
                new MongoBinaryExpression(MongoBinaryOperator.LessThan, new MongoFieldExpression(score, "Score"),
                    new MongoConstantExpression(100, score)))
        ];

        // Each arithmetic operator.
        foreach (var op in new[]
                 {
                     MongoBinaryOperator.Add,
                     MongoBinaryOperator.Subtract,
                     MongoBinaryOperator.Multiply,
                     MongoBinaryOperator.Divide,
                     MongoBinaryOperator.IntegerDivide,
                     MongoBinaryOperator.Modulo
                 })
        {
            yield return
            [
                new MongoBinaryExpression(op, new MongoFieldExpression(age, "Age"), new MongoFieldExpression(score, "Score"))
            ];
        }

        // A MongoSizeExpression, and a MongoFilteredSizeExpression.
        yield return [new MongoSizeExpression("Posts", typeof(int), nullSafe: true)];
        yield return
        [
            new MongoFilteredSizeExpression(
                "Posts",
                new MongoBinaryExpression(
                    MongoBinaryOperator.GreaterThan,
                    new MongoElementRefExpression("Rank", typeof(int)),
                    new MongoConstantExpression(0, forSerialization: null)),
                typeof(int))
        ];

        // A MongoInExpression (client-collection Contains → $in).
        yield return
        [
            new MongoInExpression(
                new MongoFieldExpression(age, "Age"), new MongoConstantExpression(new[] { 1, 2 }, age), negated: false)
        ];

        // A MongoUnaryExpression{Not} over a renderable operand.
        yield return
        [
            new MongoUnaryExpression(
                MongoUnaryOperator.Not,
                new MongoBinaryExpression(MongoBinaryOperator.Equal, new MongoFieldExpression(age, "Age"),
                    new MongoConstantExpression(5, age)))
        ];
    }

    public static IEnumerable<object[]> UnrenderableNodes()
    {
        // A MongoElemMatchExpression.
        yield return
        [
            new MongoElemMatchExpression(
                "Posts",
                new MongoBinaryExpression(MongoBinaryOperator.GreaterThan,
                    new MongoElementRefExpression("Rank", typeof(int)), new MongoConstantExpression(0, forSerialization: null)),
                negated: false)
        ];

        // A MongoFilteredSizeExpression whose element predicate is one of the above — proves CanRender recurses.
        yield return
        [
            new MongoFilteredSizeExpression(
                "Posts",
                new MongoElemMatchExpression(
                    "Comments",
                    new MongoBinaryExpression(MongoBinaryOperator.GreaterThan,
                        new MongoElementRefExpression("Rank", typeof(int)), new MongoConstantExpression(0, forSerialization: null)),
                    negated: false),
                typeof(int))
        ];
    }

    // MongoConvertExpression — the $toX node

    [Theory]
    [InlineData(typeof(int), "$toInt")]
    [InlineData(typeof(long), "$toLong")]
    [InlineData(typeof(double), "$toDouble")]
    [InlineData(typeof(decimal), "$toDecimal")]
    public void Convert_node_renders_the_matching_to_operator(Type target, string op)
    {
        var node = new MongoConvertExpression(new MongoElementRefExpression("D", typeof(double)), target);

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal(BsonDocument.Parse($$"""{ "{{op}}" : "$D" }"""), rendered.AsBsonDocument);
    }

    [Fact]
    public void Convert_node_wraps_a_parameter_operand_in_literal()
    {
        // An object-typed parameter may hold a "$"-prefixed string or a document; bare, $toString would evaluate it
        // as a field path or an expression.
        var node = new MongoConvertExpression(
            new MongoParameterExpression("__p_0", forSerialization: null), typeof(string));

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal(
            BsonDocument.Parse("""{ "$toString" : { "$literal" : { "__mongoef_param__" : 0 } } }"""),
            rendered.AsBsonDocument);
    }

    [Fact]
    public void Convert_node_wraps_a_string_constant_operand_in_literal()
    {
        var node = new MongoConvertExpression(new MongoConstantExpression("$Label", forSerialization: null), typeof(int));

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal(BsonDocument.Parse("""{ "$toInt" : { "$literal" : "$Label" } }"""), rendered.AsBsonDocument);
    }

    [Fact]
    public void Convert_node_leaves_a_numeric_constant_operand_bare()
    {
        var node = new MongoConvertExpression(new MongoConstantExpression(5, forSerialization: null), typeof(string));

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal(BsonDocument.Parse("""{ "$toString" : 5 }"""), rendered.AsBsonDocument);
    }

    [Theory]
    [InlineData(typeof(short))]
    [InlineData(typeof(uint))]
    [InlineData(typeof(float))]
    public void Convert_node_to_a_target_MQL_cannot_express_is_not_renderable(Type target)
    {
        // MQL has no $toShort/$toUInt/$toFloat (driver-LINQ throws for these too), so declining is correct.
        Assert.Null(MongoConvertExpression.ToOperatorFor(target));
        Assert.False(MongoAggregationExpressionRenderer.CanRender(
            new MongoConvertExpression(new MongoElementRefExpression("I", typeof(int)), target)));
    }

    [Fact]
    public void Convert_node_is_NOT_query_dialect_renderable()
    {
        // $expr is a server error inside $elemMatch, so an aggregation-only node must never be admitted by the
        // query-dialect classifier.
        Assert.False(MongoQueryLanguageRenderer.IsQueryDialectRenderable(
            new MongoConvertExpression(new MongoElementRefExpression("D", typeof(double)), typeof(int))));
    }

    [Fact]
    public void Convert_node_reports_unrenderable_when_its_OPERAND_is()
    {
        // $elemMatch is $match-only (server error inside $expr); wrapping it in a convert must not make it
        // renderable.
        var unrenderable = new MongoElemMatchExpression(
            "Posts",
            new MongoBinaryExpression(MongoBinaryOperator.GreaterThan,
                new MongoElementRefExpression("Rank", typeof(int)), new MongoConstantExpression(0, forSerialization: null)),
            negated: false);

        Assert.False(MongoAggregationExpressionRenderer.CanRender(
            new MongoConvertExpression(unrenderable, typeof(int))));
    }

    // MongoOuterFieldExpression — always renders at document root

    [Fact]
    public void MongoOuterFieldExpression_renders_at_document_root_with_no_element_variable()
    {
        var status = GetProperty<Customer>("Status");
        var node = new MongoOuterFieldExpression(status, "Status");

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal((BsonValue)"$Status", rendered);
    }

    [Fact]
    public void MongoOuterFieldExpression_renders_at_document_root_even_inside_a_filter_scope()
    {
        // Unlike MongoFieldExpression, an elementVariable in scope must not change its rendering: it always
        // means the enclosing document.
        var status = GetProperty<Customer>("Status");
        var node = new MongoOuterFieldExpression(status, "Status");

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable(), elementVariable: "e");

        Assert.Equal((BsonValue)"$Status", rendered);
    }

    [Fact]
    public void MongoOuterFieldExpression_can_render()
    {
        var status = GetProperty<Customer>("Status");
        Assert.True(MongoAggregationExpressionRenderer.CanRender(new MongoOuterFieldExpression(status, "Status")));
    }

    [Fact]
    public void Renders_not_equal_null_lookup_check_as_ne_against_the_alias_field()
    {
        var node = new MongoLookupNullCheckExpression("_lookup_Manager", isNotNull: true);
        var placeholders = new PlaceholderTable();

        var rendered = MongoAggregationExpressionRenderer.Render(node, placeholders);

        // $ifNull-wrapped: after $lookup+$unwind(preserveNullAndEmptyArrays), an unmatched row's alias field is
        // missing, and aggregation $ne doesn't equate missing with null, so a bare comparison says "not null".
        Assert.Equal(
            new BsonDocument("$ne",
                new BsonArray { new BsonDocument("$ifNull", new BsonArray { "$_lookup_Manager", BsonNull.Value }), BsonNull.Value }),
            rendered);
    }

    [Fact]
    public void Renders_equal_null_lookup_check_as_eq_against_the_alias_field()
    {
        var node = new MongoLookupNullCheckExpression("_lookup_Manager", isNotNull: false);
        var placeholders = new PlaceholderTable();

        var rendered = MongoAggregationExpressionRenderer.Render(node, placeholders);

        // Same $ifNull wrap as the $ne case above.
        Assert.Equal(
            new BsonDocument("$eq",
                new BsonArray { new BsonDocument("$ifNull", new BsonArray { "$_lookup_Manager", BsonNull.Value }), BsonNull.Value }),
            rendered);
    }

    [Fact]
    public void CanRender_reports_true_for_a_lookup_null_check()
    {
        Assert.True(MongoAggregationExpressionRenderer.CanRender(
            new MongoLookupNullCheckExpression("_lookup_Manager", isNotNull: true)));
    }

    [Fact]
    public void MongoQuantifierExpression_Any_renders_as_anyElementTrue_over_map()
    {
        var elementPredicate = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoFieldExpression(NameProperty(), "Rank"),
            new MongoConstantExpression(5, forSerialization: null));
        var node = new MongoQuantifierExpression(
            new MongoElementRefExpression("Posts", typeof(object)), elementPredicate, MongoExpressionTranslator.MongoQuantifierKind.Any);

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal(
            BsonDocument.Parse(
                "{ $anyElementTrue: { $map: { input: { $ifNull: ['$Posts', []] }, as: 'e', "
                + "in: { $gt: ['$$e.Rank', 5] } } } }"),
            rendered);
    }

    [Fact]
    public void MongoQuantifierExpression_All_renders_as_allElementsTrue_over_map()
    {
        var elementPredicate = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoFieldExpression(NameProperty(), "Rank"),
            new MongoConstantExpression(5, forSerialization: null));
        var node = new MongoQuantifierExpression(
            new MongoElementRefExpression("Posts", typeof(object)), elementPredicate, MongoExpressionTranslator.MongoQuantifierKind.All);

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal(
            BsonDocument.Parse(
                "{ $allElementsTrue: { $map: { input: { $ifNull: ['$Posts', []] }, as: 'e', "
                + "in: { $gt: ['$$e.Rank', 5] } } } }"),
            rendered);
    }

    [Fact]
    public void MongoQuantifierExpression_can_render()
    {
        var node = new MongoQuantifierExpression(
            new MongoElementRefExpression("Posts", typeof(object)),
            new MongoFieldExpression(NameProperty(), "Active"),
            MongoExpressionTranslator.MongoQuantifierKind.Any);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));
    }

    // MongoRegexExpression with a field Term — $indexOfCP/$strLenCP rendering

    [Fact]
    public void Renders_field_to_field_starts_with_via_indexOfCP()
    {
        var status = GetProperty<Customer>("Status");
        var nickname = GetProperty<Customer>("Nickname");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.StartsWith,
            new MongoFieldExpression(nickname, "Nickname"), negated: false);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$eq" : [{ "$indexOfCP" : ["$Status", "$Nickname"] }, 0] }""",
            result.ToJson());
    }

    [Fact]
    public void Renders_field_to_field_contains_via_indexOfCP()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Contains,
            new MongoFieldExpression(status, "Status"), negated: false);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$gte" : [{ "$indexOfCP" : ["$Status", "$Status"] }, 0] }""",
            result.ToJson());
    }

    [Fact]
    public void Renders_negated_field_to_field_ends_with_via_indexOfCP_and_strLenCP()
    {
        var status = GetProperty<Customer>("Status");
        var nickname = GetProperty<Customer>("Nickname");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.EndsWith,
            new MongoFieldExpression(nickname, "Nickname"), negated: true);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$not" : [{ "$let" : { "vars" : { "start" : { "$subtract" : [{ "$strLenCP" : "$Status" }, { "$strLenCP" : "$Nickname" }] } }, "in" : { "$and" : [{ "$gte" : ["$$start", 0] }, { "$eq" : [{ "$indexOfCP" : ["$Status", "$Nickname", "$$start"] }, "$$start"] }] } } }] }""",
            result.ToJson());
    }

    // MongoRegexExpression with a constant/parameter Term — $regexMatch with the same BSON regex the query dialect
    // uses (Unicode-correct "i", unlike the ASCII-only $toLower fold of the field-term case).

    [Fact]
    public void CanRender_reports_true_for_a_constant_term_regex()
    {
        var status = GetProperty<Customer>("Status");
        var node = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.StartsWith,
            new MongoConstantExpression("S", forSerialization: null), negated: false);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));
    }

    [Fact]
    public void Renders_constant_term_starts_with_via_regexMatch()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.StartsWith,
            new MongoConstantExpression("S.", forSerialization: null), negated: false);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$regexMatch" : { "input" : "$Status", "regex" : { "$regularExpression" : { "pattern" : "^S\\.", "options" : "s" } } } }""",
            result.ToJson());
    }

    [Fact]
    public void Renders_negated_case_insensitive_constant_term_contains_via_regexMatch_not_toLower()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Contains,
            new MongoConstantExpression("ÉCO", forSerialization: null), negated: true, caseInsensitive: true);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$not" : [{ "$regexMatch" : { "input" : "$Status", "regex" : { "$regularExpression" : { "pattern" : "ÉCO", "options" : "is" } } } }] }""",
            result.ToJson());
    }

    [Fact]
    public void Renders_parameter_term_ends_with_via_a_regex_placeholder()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.EndsWith,
            new MongoParameterExpression("__p_0", forSerialization: null), negated: false, caseInsensitive: true);
        var placeholders = new PlaceholderTable();

        var result = MongoAggregationExpressionRenderer.Render(expr, placeholders);

        Assert.Equal(
            """{ "$regexMatch" : { "input" : "$Status", "regex" : { "__mongoef_param__" : 0 } } }""",
            result.ToJson());
        var entry = Assert.Single(placeholders.Entries);
        Assert.Equal(MongoRegexKind.EndsWith, entry.RegexKind);
        Assert.Equal("is", entry.RegexOptions);
    }

    [Fact]
    public void Like_with_a_constant_pattern_renders_via_case_insensitive_regexMatch()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Like,
            new MongoConstantExpression("S%", forSerialization: null), negated: false);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(expr));
        Assert.Equal(
            """{ "$regexMatch" : { "input" : "$Status", "regex" : { "$regularExpression" : { "pattern" : "^S.*\\z", "options" : "is" } } } }""",
            MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable()).ToJson());
    }

    // Equal/NotEqual against null: $eq/$ne don't equate missing with null, so the other side is $ifNull-wrapped.

    [Theory]
    [InlineData(nameof(MongoBinaryOperator.Equal), "$eq")]
    [InlineData(nameof(MongoBinaryOperator.NotEqual), "$ne")]
    public void Comparison_against_a_null_constant_treats_a_missing_field_as_null(string op, string mql)
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoBinaryExpression(
            Enum.Parse<MongoBinaryOperator>(op), new MongoFieldExpression(status, "Status"), new MongoConstantExpression(null, forSerialization: null));

        Assert.Equal(
            $$"""{ "{{mql}}" : [{ "$ifNull" : ["$Status", null] }, null] }""",
            MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable()).ToJson());
    }

    [Fact]
    public void Comparison_against_a_parameter_treats_a_missing_field_as_null_on_either_side()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoParameterExpression("__p_0", forSerialization: null),
            new MongoFieldExpression(status, "Status"));

        Assert.Equal(
            """{ "$eq" : [{ "$literal" : { "__mongoef_param__" : 0 } }, { "$ifNull" : ["$Status", null] }] }""",
            MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable()).ToJson());
    }

    [Fact]
    public void Comparison_against_a_non_null_constant_is_not_ifNull_wrapped()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.Equal, new MongoFieldExpression(status, "Status"), new MongoConstantExpression("S", forSerialization: null));

        Assert.Equal(
            """{ "$eq" : ["$Status", { "$literal" : "S" }] }""",
            MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable()).ToJson());
    }

    // MongoRegexExpression.Exact — always $regexMatch with a literal BSON regex, never $toLower-folded $eq
    // (see MongoExpressionTranslatorStringEqualsTests / NativeStringCaseInsensitiveMatchTests for why: $toLower
    // is ASCII-only).

    [Fact]
    public void Renders_exact_case_insensitive_constant_term_via_regexMatch()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Exact,
            new MongoConstantExpression("seattle", forSerialization: null), negated: false, caseInsensitive: true);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(expr));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$regexMatch" : { "input" : "$Status", "regex" : { "$regularExpression" : { "pattern" : "^seattle\\z", "options" : "is" } } } }""",
            result.ToJson());
    }

    // "$" also matches before a trailing "\n", so "seattle\n" would equal "seattle"; "\z" is end-of-string only.
    [Fact]
    public void Exact_pattern_is_anchored_at_the_absolute_end()
    {
        Assert.Equal("^seattle\\z", MongoRegexPatternBuilder.BuildPattern("seattle", MongoRegexKind.Exact));
    }

    [Fact]
    public void CanRender_reports_false_for_a_field_to_field_exact_term()
    {
        var status = GetProperty<Customer>("Status");
        var nickname = GetProperty<Customer>("Nickname");
        var node = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Exact,
            new MongoFieldExpression(nickname, "Nickname"), negated: false, caseInsensitive: true);

        Assert.False(MongoAggregationExpressionRenderer.CanRender(node));
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable()));
    }

    // MongoRegexExpression.Pattern — Regex.IsMatch(field, constantPattern[, options]) — always $regexMatch with
    // the pattern unescaped/unanchored and options taken verbatim from PatternOptions, never $toLower-folded.

    [Fact]
    public void CanRender_reports_true_for_a_constant_pattern_term()
    {
        var status = GetProperty<Customer>("Status");
        var node = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoConstantExpression("^S", forSerialization: null), negated: false, patternOptions: "im");

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));
    }

    [Fact]
    public void CanRender_reports_true_for_a_field_pattern_term()
    {
        var status = GetProperty<Customer>("Status");
        var nickname = GetProperty<Customer>("Nickname");
        var node = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoFieldExpression(nickname, "Nickname"), negated: false);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));
    }

    [Fact]
    public void CanRender_reports_true_for_a_parameter_pattern_term()
    {
        var status = GetProperty<Customer>("Status");
        var node = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoParameterExpression("p", forSerialization: null), negated: false);

        Assert.True(MongoAggregationExpressionRenderer.CanRender(node));
    }

    [Fact]
    public void CanRender_reports_false_for_a_pattern_term_that_is_neither_constant_parameter_nor_field()
    {
        var status = GetProperty<Customer>("Status");
        var node = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoConstantExpression(5, forSerialization: null), negated: false);

        Assert.False(MongoAggregationExpressionRenderer.CanRender(node));
    }

    [Fact]
    public void Renders_field_pattern_term_via_regexMatch_with_the_field_as_regex()
    {
        var status = GetProperty<Customer>("Status");
        var nickname = GetProperty<Customer>("Nickname");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoFieldExpression(nickname, "Nickname"), negated: false, patternOptions: "i");

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$regexMatch" : { "input" : "$Status", "regex" : "$Nickname", "options" : "i" } }""",
            result.ToJson());
    }

    [Fact]
    public void Renders_parameter_pattern_term_as_a_literal_regex()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoParameterExpression("p", forSerialization: null), negated: false);
        var placeholders = new PlaceholderTable();

        var result = MongoAggregationExpressionRenderer.Render(expr, placeholders);

        var regexMatch = result["$regexMatch"].AsBsonDocument;
        Assert.Equal("$Status", regexMatch["input"].AsString);
        Assert.True(regexMatch["regex"].AsBsonDocument.Contains("$literal"));
        Assert.Equal("", regexMatch["options"].AsString);
    }

    [Fact]
    public void Renders_pattern_term_via_regexMatch_with_its_own_options()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoConstantExpression("^S", forSerialization: null), negated: false, patternOptions: "im");

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$regexMatch" : { "input" : "$Status", "regex" : { "$literal" : "^S" }, "options" : "im" } }""",
            result.ToJson());
    }

    [Fact]
    public void Renders_negated_pattern_term_wraps_regexMatch_in_not()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoRegexExpression(
            new MongoFieldExpression(status, "Status"), MongoRegexKind.Pattern,
            new MongoConstantExpression("^S", forSerialization: null), negated: true, patternOptions: "");

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$not" : [{ "$regexMatch" : { "input" : "$Status", "regex" : { "$literal" : "^S" }, "options" : "" } }] }""",
            result.ToJson());
    }

    [Fact]
    public void Remove_sentinel_renders_as_the_REMOVE_system_variable()
    {
        var node = new MongoElementRefExpression(MongoElementRefExpression.RemoveSentinelPath, typeof(object));

        var rendered = MongoAggregationExpressionRenderer.Render(node, new PlaceholderTable());

        Assert.Equal("$$REMOVE", rendered.AsString);
    }

    // A "$"-prefixed constant used as a $ifNull/$cond branch must be $literal-wrapped (as RenderProject does at
    // top level); otherwise MongoDB reads it as a field path.

    [Fact]
    public void Coalesce_right_branch_dollar_prefixed_constant_is_literal_wrapped()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoCoalesceExpression(
            new MongoFieldExpression(status, "Status"),
            new MongoConstantExpression("$Year", forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$ifNull" : ["$Status", { "$literal" : "$Year" }] }""",
            result.ToJson());
    }

    [Fact]
    public void Conditional_else_branch_dollar_prefixed_constant_is_literal_wrapped()
    {
        var status = GetProperty<Customer>("Status");
        var nickname = GetProperty<Customer>("Nickname");
        var expr = new MongoConditionalExpression(
            new MongoBinaryExpression(
                MongoBinaryOperator.Equal, new MongoFieldExpression(status, "Status"), new MongoFieldExpression(nickname, "Nickname")),
            new MongoConstantExpression("match", forSerialization: null),
            new MongoConstantExpression("$Year", forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$cond" : { "if" : { "$eq" : ["$Status", "$Nickname"] }, "then" : { "$literal" : "match" }, "else" : { "$literal" : "$Year" } } }""",
            result.ToJson());
    }

    [Fact]
    public void IndexOf_needle_dollar_prefixed_constant_is_literal_wrapped()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoStringIndexOfExpression(
            new MongoFieldExpression(status, "Text"),
            new MongoConstantExpression("$Text", forSerialization: null),
            new MongoConstantExpression(2, forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$indexOfCP" : ["$Text", { "$literal" : "$Text" }, 2] }""",
            result.ToJson());
    }

    [Fact]
    public void Substring_one_arg_length_derived_from_strLenCP()
    {
        var status = GetProperty<Customer>("Status");
        var expr = new MongoSubstringExpression(
            new MongoFieldExpression(status, "Text"),
            new MongoConstantExpression(1, forSerialization: null),
            length: null);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Text", null] }, null] }, "then" : null, "else" : { "$substrCP" : ["$Text", 1, { "$subtract" : [{ "$strLenCP" : { "$ifNull" : ["$Text", ""] } }, 1] }] } } }""",
            result.ToJson());
    }

    [Fact]
    public void Replace_find_and_replacement_are_literal_wrapped()
    {
        var status = GetProperty<Customer>("Status");
        var textField = new MongoFieldExpression(status, "Text");
        var expr = new MongoReplaceExpression(
            textField,
            new MongoConstantExpression("$Text", forSerialization: null),
            new MongoConstantExpression("x", forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$replaceAll" : { "input" : "$Text", "find" : { "$literal" : "$Text" }, "replacement" : { "$ifNull" : [{ "$literal" : "x" }, ""] } } }""",
            result.ToJson());
    }

    [Fact]
    public void StringCompare_dollar_prefixed_constant_is_literal_wrapped()
    {
        var status = GetProperty<Customer>("Status");
        var textField = new MongoFieldExpression(status, "Text");
        var expr = new MongoStringCompareExpression(textField, new MongoConstantExpression("$Text", forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$cmp" : ["$Text", { "$literal" : "$Text" }] }""",
            result.ToJson());
    }

    // Every string constant/parameter operand is $literal-wrapped; a "$"-prefixed value would otherwise be read
    // as a field path (e.g. comparing against a "$PasswordHash" search term compares against that field).

    private static MongoExpression TextField() => new MongoFieldExpression(GetProperty<Customer>("Status"), "Text");

    private static MongoExpression Dollar(string value = "$Text") => new MongoConstantExpression(value, forSerialization: null);

    [Theory]
    [InlineData("Equal", "$eq")]
    [InlineData("NotEqual", "$ne")]
    [InlineData("LessThan", "$lt")]
    [InlineData("GreaterThanOrEqual", "$gte")]
    public void Comparison_dollar_prefixed_constant_operand_is_literal_wrapped(string op, string mql)
    {
        var expr = new MongoBinaryExpression(
            Enum.Parse<MongoBinaryOperator>(op),
            new MongoReplaceExpression(TextField(), Dollar("zz"), Dollar("yy")),
            Dollar());

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        const string replace
            = """{ "$replaceAll" : { "input" : "$Text", "find" : { "$literal" : "zz" }, "replacement" : { "$ifNull" : [{ "$literal" : "yy" }, ""] } } }""";
        var comparison = $$"""{ "{{mql}}" : [{{replace}}, { "$literal" : "$Text" }] }""";

        // `<` has the (string-typed, so may-be-null) left operand on its lower side, so it also carries the
        // relational null guard; the other operators' lower side is the non-null constant, or they are $eq/$ne.
        Assert.Equal(
            op == "LessThan" ? $$"""{ "$and" : [{ "$gt" : [{{replace}}, null] }, {{comparison}}] }""" : comparison,
            result.ToJson());
    }

    [Fact]
    public void Comparison_parameter_operand_is_literal_wrapped()
    {
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoReplaceExpression(TextField(), Dollar("zz"), Dollar("yy")),
            new MongoParameterExpression("p", forSerialization: null));

        var placeholders = new PlaceholderTable();
        var result = MongoAggregationExpressionRenderer.Render(expr, placeholders);

        Assert.Equal(
            $$"""{ "$literal" : { "{{PlaceholderTable.SentinelKey}}" : 0 } }""",
            result["$eq"][1].ToJson());
    }

    [Fact]
    public void Comparison_numeric_constant_operand_is_not_wrapped()
    {
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoStringLengthExpression(TextField()),
            new MongoConstantExpression(5, forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal("""{ "$gt" : [{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Text", null] }, null] }, "then" : null, "else" : { "$strLenCP" : "$Text" } } }, 5] }""", result.ToJson());
    }

    [Fact]
    public void Concat_dollar_prefixed_constant_and_parameter_operands_are_literal_wrapped()
    {
        var expr = new MongoConcatExpression(
            [TextField(), Dollar("$Order"), new MongoParameterExpression("p", forSerialization: null)]);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            $$"""{ "$concat" : [{ "$ifNull" : ["$Text", ""] }, { "$literal" : "$Order" }, { "$ifNull" : [{ "$literal" : { "{{PlaceholderTable.SentinelKey}}" : 0 } }, ""] }] }""",
            result.ToJson());
    }

    [Fact]
    public void IndexOf_dollar_prefixed_constant_haystack_is_literal_wrapped()
    {
        var expr = new MongoStringIndexOfExpression(Dollar("$Order"), TextField());

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal("""{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Text", null] }, null] }, "then" : null, "else" : { "$indexOfCP" : [{ "$literal" : "$Order" }, "$Text"] } } }""", result.ToJson());
    }

    [Fact]
    public void Trim_dollar_constant_chars_are_literal_wrapped()
    {
        var expr = new MongoTrimExpression(TextField(), MongoTrimSide.Both, Dollar("$"));

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal("""{ "$trim" : { "input" : "$Text", "chars" : { "$literal" : "$" } } }""", result.ToJson());
    }

    [Fact]
    public void Computed_in_constant_string_values_are_literal_wrapped()
    {
        var expr = new MongoComputedInExpression(
            new MongoReplaceExpression(TextField(), Dollar("zz"), Dollar("yy")),
            new MongoConstantExpression(new[] { "$Text", "a" }, forSerialization: null),
            negated: false);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal("""{ "$literal" : ["$Text", "a"] }""", result["$in"][1].ToJson());
    }

    [Fact]
    public void IsMatch_dollar_prefixed_constant_input_is_literal_wrapped()
    {
        var expr = new MongoRegexExpression(TextField(), MongoRegexKind.IsMatch, Dollar("$Order"), negated: false);

        var result = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$regexMatch" : { "input" : { "$literal" : "$Order" }, "regex" : "$Text", "options" : "" } }""",
            result.ToJson());
    }

    // Null guard on the "less" side of a relational comparison. The aggregation dialect orders null (and missing)
    // below every value; C# lifted semantics make any comparison with a null operand false.

    [Fact]
    public void Less_than_over_a_nullable_operand_is_null_guarded()
    {
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.LessThan,
            new MongoElementRefExpression("__agg0", typeof(int?)),
            new MongoConstantExpression(100, forSerialization: null));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$and" : [{ "$gt" : ["$__agg0", null] }, { "$lt" : ["$__agg0", 100] }] }""",
            rendered.ToJson());
    }

    [Fact]
    public void Greater_than_guards_its_right_operand_not_its_left()
    {
        // `5 > v` / `a > b`: the right side is the lower one; a null left side already answers false.
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThanOrEqual,
            new MongoElementRefExpression("A", typeof(int?)),
            new MongoElementRefExpression("B", typeof(int?)));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$and" : [{ "$gt" : ["$B", null] }, { "$gte" : ["$A", "$B"] }] }""",
            rendered.ToJson());
    }

    [Fact]
    public void Relational_comparison_over_non_nullable_operands_is_not_guarded()
    {
        var age = GetProperty<Customer>("Age");
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.LessThanOrEqual,
            new MongoFieldExpression(age, "Age"),
            new MongoConstantExpression(5, forSerialization: null));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal("""{ "$lte" : ["$Age", 5] }""", rendered.ToJson());
    }

    [Fact]
    public void Equality_over_a_nullable_operand_is_not_guarded()
    {
        // $eq/$ne already answer C#'s null == c / null != c.
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoElementRefExpression("__agg0", typeof(int?)),
            new MongoConstantExpression(7, forSerialization: null));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal("""{ "$eq" : ["$__agg0", 7] }""", rendered.ToJson());
    }

    [Fact]
    public void Negated_guarded_comparison_wraps_the_whole_guard()
    {
        // !(v < 100) is true for a null v: $not over the guarded pair gives exactly that.
        var expr = new MongoUnaryExpression(
            MongoUnaryOperator.Not,
            new MongoBinaryExpression(
                MongoBinaryOperator.LessThan,
                new MongoElementRefExpression("__agg0", typeof(int?)),
                new MongoConstantExpression(100, forSerialization: null)));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$not" : [{ "$and" : [{ "$gt" : ["$__agg0", null] }, { "$lt" : ["$__agg0", 100] }] }] }""",
            rendered.ToJson());
    }

    [Fact]
    public void Element_scoped_relational_comparison_is_guarded_on_the_element_field()
    {
        // $filter/$map element predicates are guarded too, and the guard reads the element-scoped field.
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.LessThan,
            new MongoElementRefExpression("Rank", typeof(int?)),
            new MongoConstantExpression(0, forSerialization: null));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable(), elementVariable: "e");

        Assert.Equal(
            """{ "$and" : [{ "$gt" : ["$$e.Rank", null] }, { "$lt" : ["$$e.Rank", 0] }] }""",
            rendered.ToJson());
    }

    [Fact]
    public void Filtered_size_element_predicate_is_guarded_inside_the_filter_cond()
    {
        var expr = new MongoFilteredSizeExpression(
            "Posts",
            new MongoBinaryExpression(
                MongoBinaryOperator.GreaterThan,
                new MongoConstantExpression(0, forSerialization: null),
                new MongoElementRefExpression("Rank", typeof(int?))),
            typeof(int));

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$size" : { "$filter" : { "input" : { "$ifNull" : ["$Posts", []] }, "as" : "e", "cond" : { "$and" : [{ "$gt" : ["$$e.Rank", null] }, { "$gt" : [0, "$$e.Rank"] }] } } } }""",
            rendered.ToJson());
    }

    [Fact]
    public void Quantifier_element_predicate_is_guarded_inside_the_map()
    {
        var expr = new MongoQuantifierExpression(
            new MongoElementRefExpression("Posts", typeof(int?[])),
            new MongoBinaryExpression(
                MongoBinaryOperator.LessThanOrEqual,
                new MongoElementRefExpression("Rank", typeof(int?)),
                new MongoConstantExpression(-5, forSerialization: null)),
            MongoExpressionTranslator.MongoQuantifierKind.All);

        var rendered = MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable());

        Assert.Equal(
            """{ "$allElementsTrue" : { "$map" : { "input" : { "$ifNull" : ["$Posts", []] }, "as" : "e", "in" : { "$and" : [{ "$gt" : ["$$e.Rank", null] }, { "$lte" : ["$$e.Rank", -5] }] } } } }""",
            rendered.ToJson());
    }

    [Fact]
    public void Guarded_parameter_operand_gets_a_single_placeholder()
    {
        var age = GetProperty<Customer>("Age");
        var expr = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoFieldExpression(age, "Age"),
            new MongoParameterExpression("__p", forSerialization: null));
        var placeholders = new PlaceholderTable();

        var rendered = MongoAggregationExpressionRenderer.Render(expr, placeholders).AsBsonDocument;

        Assert.Single(placeholders.Entries);
        var conjuncts = rendered["$and"].AsBsonArray;
        Assert.Equal(conjuncts[1]["$gt"].AsBsonArray[1], conjuncts[0]["$gt"].AsBsonArray[0]);
        Assert.NotSame(conjuncts[1]["$gt"].AsBsonArray[1], conjuncts[0]["$gt"].AsBsonArray[0]);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(5, false)]
    public void MayBeNull_decides_a_constant_by_its_value(int? value, bool expected)
        => Assert.Equal(
            expected,
            MongoAggregationExpressionRenderer.MayBeNull(new MongoConstantExpression(value, forSerialization: null)));

    [Fact]
    public void MayBeNull_sees_through_null_propagating_operators()
    {
        var age = GetProperty<Customer>("Age");
        var nullable = new MongoElementRefExpression("R", typeof(int?));
        var nonNullable = new MongoFieldExpression(age, "Age");

        Assert.True(MongoAggregationExpressionRenderer.MayBeNull(
            new MongoBinaryExpression(MongoBinaryOperator.Add, nonNullable, nullable)));
        Assert.True(MongoAggregationExpressionRenderer.MayBeNull(
            new MongoDatePartExpression(new MongoElementRefExpression("D", typeof(DateTime?)), MongoDatePart.Year)));
        Assert.True(MongoAggregationExpressionRenderer.MayBeNull(new MongoParameterExpression("p", forSerialization: null)));
        Assert.False(MongoAggregationExpressionRenderer.MayBeNull(
            new MongoBinaryExpression(MongoBinaryOperator.Add, nonNullable, new MongoConstantExpression(1, forSerialization: null))));
        Assert.False(MongoAggregationExpressionRenderer.MayBeNull(new MongoSizeExpression("Posts", typeof(int))));
    }

    // `o.OrderDate.Value.Year` over a null OrderDate: $year answers null, which a non-nullable read would take as 0.
    [Fact]
    public void ClassifyNonNullableValueRead_throws_on_null_for_a_date_part_over_a_nullable_date()
    {
        var nullableDate = new MongoElementRefExpression("D", typeof(DateTime?));

        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(int), new MongoDatePartExpression(nullableDate, MongoDatePart.Year)));
        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(TimeSpan), new MongoDatePartExpression(nullableDate, MongoDatePart.TimeOfDay)));
        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(int), new MongoBinaryExpression(MongoBinaryOperator.Add,
                new MongoDatePartExpression(nullableDate, MongoDatePart.Month), new MongoConstantExpression(1, forSerialization: null))));
        // A nullable read wants the null itself.
        Assert.Equal(NonNullableValueRead.Plain, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(int?), new MongoDatePartExpression(nullableDate, MongoDatePart.Year)));
    }

    [Fact]
    public void ClassifyNonNullableValueRead_throws_on_null_for_date_arithmetic_and_offset_local_over_a_nullable_date()
    {
        var nullableDate = new MongoElementRefExpression("D", typeof(DateTime?));
        var one = new MongoConstantExpression(1, forSerialization: null);

        // `o.D.Value.AddDays(1)` read as DateTime: $dateAdd answers null for a null start date.
        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(nullableDate, MongoDateAddUnit.Day, one)));
        // Non-nullable start date: plain.
        Assert.Equal(NonNullableValueRead.Plain, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(new MongoElementRefExpression("E", typeof(DateTime)), MongoDateAddUnit.Day, one)));
        // A group key / accumulator over a date operator counts too: it declines rather than read the null as 0 (EF-461).
        Assert.True(MongoAggregationExpressionRenderer.MayBeNullBehindNonNullableType(
            new MongoDateAddExpression(nullableDate, MongoDateAddUnit.Day, one)));
    }

    // `x.When.AddDays(days)`: a $dateAdd amount bound from a query parameter is judged by the parameter's CLR type.
    [Fact]
    public void ClassifyNonNullableValueRead_judges_a_parameter_date_add_amount_by_its_clr_type()
    {
        var date = new MongoElementRefExpression("E", typeof(DateTime));

        // A captured non-nullable amount (int or the widened double AddDays takes) is never null: plain.
        Assert.Equal(NonNullableValueRead.Plain, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(date, MongoDateAddUnit.Day,
                new MongoParameterExpression("__days_0", forSerialization: null, valueType: typeof(double)))));
        Assert.Equal(NonNullableValueRead.Plain, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(date, MongoDateAddUnit.Day,
                new MongoParameterExpression("__days_0", forSerialization: null, valueType: typeof(int)))));
        // A nullable-typed amount may be null, as before.
        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(date, MongoDateAddUnit.Day,
                new MongoParameterExpression("__days_0", forSerialization: null, valueType: typeof(int?)))));
        // An untyped parameter keeps the conservative answer.
        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(date, MongoDateAddUnit.Day,
                new MongoParameterExpression("__days_0", forSerialization: null))));
        // A possibly-null stored amount (`AddDays(x.N.Value)`) still throws on null.
        Assert.Equal(NonNullableValueRead.ThrowOnNull, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(DateTime), new MongoDateAddExpression(date, MongoDateAddUnit.Day,
                new MongoElementRefExpression("N", typeof(int?)))));
    }

    // `(x.Due - x.Start).Value.TotalDays` as a group key or accumulator: the date difference ($subtract of two dates,
    // EF-246) is null when either date is, which the read would take as 0 where C# throws.
    [Fact]
    public void MayBeNullBehindNonNullableType_counts_a_date_difference_over_a_nullable_date()
    {
        var date = new MongoElementRefExpression("S", typeof(DateTime));
        var nullableDate = new MongoElementRefExpression("D", typeof(DateTime?));
        static MongoExpression Total(MongoExpression left, MongoExpression right)
            => new MongoConvertExpression(
                new MongoBinaryExpression(
                    MongoBinaryOperator.Divide,
                    new MongoBinaryExpression(MongoBinaryOperator.Subtract, left, right),
                    new MongoConstantExpression(86_400_000d, forSerialization: null)),
                typeof(double));

        Assert.True(MongoAggregationExpressionRenderer.MayBeNullBehindNonNullableType(Total(nullableDate, date)));
        Assert.True(MongoAggregationExpressionRenderer.MayBeNullBehindNonNullableType(Total(date, nullableDate)));
        Assert.False(MongoAggregationExpressionRenderer.MayBeNullBehindNonNullableType(Total(date, date)));
        // A captured non-nullable date is judged by its CLR type, as a date add's amount is.
        Assert.False(MongoAggregationExpressionRenderer.MayBeNullBehindNonNullableType(Total(
            date, new MongoParameterExpression("__since_0", forSerialization: null, valueType: typeof(DateTime)))));
        Assert.True(MongoAggregationExpressionRenderer.MayBeNullBehindNonNullableType(Total(
            date, new MongoParameterExpression("__since_0", forSerialization: null, valueType: typeof(DateTime?)))));
    }

    [Fact]
    public void ClassifyNonNullableValueRead_is_plain_for_a_date_part_over_a_non_nullable_or_proven_date()
    {
        var date = new MongoElementRefExpression("D", typeof(DateTime));
        var nullableDate = new MongoElementRefExpression("N", typeof(DateTime?));

        Assert.Equal(NonNullableValueRead.Plain, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(int), new MongoDatePartExpression(date, MongoDatePart.Year)));
        // `n == null ? 0 : n.Value.Year` reads Year only where n isn't null.
        Assert.Equal(NonNullableValueRead.Plain, MongoAggregationExpressionRenderer.ClassifyNonNullableValueRead(
            typeof(int),
            new MongoConditionalExpression(
                new MongoBinaryExpression(MongoBinaryOperator.Equal, nullableDate, new MongoConstantExpression(null, forSerialization: null)),
                new MongoConstantExpression(0, forSerialization: null),
                new MongoDatePartExpression(nullableDate, MongoDatePart.Year))));
    }

    [Fact]
    public void MayBeNull_sees_null_guarded_string_operators()
    {
        var length = new MongoStringLengthExpression(TextField());
        var indexOf = new MongoStringIndexOfExpression(Dollar("abc"), TextField());

        Assert.True(MongoAggregationExpressionRenderer.MayBeNull(length));
        Assert.True(MongoAggregationExpressionRenderer.MayBeNull(indexOf));
        Assert.False(MongoAggregationExpressionRenderer.MayBeNull(new MongoStringLengthExpression(Dollar("abc"))));
        // Every possibly-null operand is coalesced to "".
        Assert.False(MongoAggregationExpressionRenderer.MayBeNull(new MongoConcatExpression([TextField(), Dollar("x")])));
    }

    [Fact]
    public void Null_guard_is_omitted_for_a_receiver_that_cannot_be_null()
    {
        var substring = new MongoSubstringExpression(
            Dollar("abc"), new MongoConstantExpression(0, forSerialization: null), new MongoConstantExpression(1, forSerialization: null));

        Assert.Equal(
            """{ "$substrCP" : [{ "$literal" : "abc" }, 0, 1] }""",
            MongoAggregationExpressionRenderer.Render(substring, new PlaceholderTable()).ToJson());
        Assert.Equal(
            """{ "$strLenCP" : { "$literal" : "abc" } }""",
            MongoAggregationExpressionRenderer.Render(new MongoStringLengthExpression(Dollar("abc")), new PlaceholderTable()).ToJson());
    }

    [Fact]
    public void Null_guard_reuses_a_parameter_needle_as_one_placeholder()
    {
        var placeholders = new PlaceholderTable();
        var expr = new MongoStringIndexOfExpression(TextField(), new MongoParameterExpression("p", forSerialization: null));

        var result = MongoAggregationExpressionRenderer.Render(expr, placeholders);

        Assert.Single(placeholders.Entries);
        Assert.Equal(
            $$"""{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : [{ "$literal" : { "{{PlaceholderTable.SentinelKey}}" : 0 } }, null] }, null] }, "then" : null, "else" : { "$indexOfCP" : ["$Text", { "$literal" : { "{{PlaceholderTable.SentinelKey}}" : 0 } }] } } }""",
            result.ToJson());
    }

    [Fact]
    public void Concat_does_not_recoalesce_an_operand_already_coalesced_to_a_non_null_value()
    {
        var expr = new MongoConcatExpression(
            [new MongoCoalesceExpression(TextField(), Dollar("")), Dollar(",")]);

        Assert.Equal(
            """{ "$concat" : [{ "$ifNull" : ["$Text", { "$literal" : "" }] }, { "$literal" : "," }] }""",
            MongoAggregationExpressionRenderer.Render(expr, new PlaceholderTable()).ToJson());
    }

    [Fact]
    public void Compare_reads_a_missing_field_as_null_only_against_an_operand_that_may_be_null()
    {
        var againstConstant = new MongoStringCompareExpression(TextField(), Dollar("a"));
        var againstField = new MongoStringCompareExpression(TextField(), TextField());

        Assert.Equal(
            """{ "$cmp" : ["$Text", { "$literal" : "a" }] }""",
            MongoAggregationExpressionRenderer.Render(againstConstant, new PlaceholderTable()).ToJson());
        Assert.Equal(
            """{ "$cmp" : [{ "$ifNull" : ["$Text", null] }, { "$ifNull" : ["$Text", null] }] }""",
            MongoAggregationExpressionRenderer.Render(againstField, new PlaceholderTable()).ToJson());
    }

    [Fact]
    public void FirstOrDefault_is_null_for_a_null_receiver_only_as_a_comparison_operand()
    {
        var first = new MongoStringFirstOrLastExpression(TextField(), MongoStringFirstOrLastKind.First);
        var b = new MongoConstantExpression("B", forSerialization: null);

        var relational = MongoAggregationExpressionRenderer.Render(
            new MongoBinaryExpression(MongoBinaryOperator.LessThan, first, b), new PlaceholderTable()).AsBsonDocument;
        var equality = MongoAggregationExpressionRenderer.Render(
            new MongoBinaryExpression(MongoBinaryOperator.Equal, first, b), new PlaceholderTable()).AsBsonDocument;
        var projected = MongoAggregationExpressionRenderer.Render(first, new PlaceholderTable());

        // Relational: the guarded form (null for a null receiver) under the $gt: [lower, null] null guard.
        var guardedLower = relational["$and"][0]["$gt"][0].AsBsonDocument;
        Assert.Equal(BsonNull.Value, guardedLower["$cond"]["then"]);
        Assert.Equal(projected, guardedLower["$cond"]["else"]);
        // Equality: the same guarded form, with no relational guard; the bare value keeps the '\0' form.
        Assert.Equal(guardedLower, equality["$eq"][0]);
        Assert.Equal("\0", projected["$cond"]["then"].AsString);
    }

    private static IProperty NameProperty() => GetProperty<Customer>("Age");
}
